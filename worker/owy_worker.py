"""Local Codex and CC-Switch worker. Bounded numeric IPC, RAM accounting, no output files."""
import json
import math
import sys
sys.dont_write_bytecode = True
import threading
import time
from pathlib import Path

sys.path.insert(0, str(Path(__file__).parent / 'tokenscope'))
from live_probe import DISCOVERY_SECONDS, Probe
from live_meter import ReceivedOutput, project_sources, validate_packet

MAX_FRAME_BYTES = 128 * 1024


class WindowsProbe(Probe):
    """Skip idle recursive walks. Open tails and telemetry still run every tick."""
    def __init__(self, config):
        import ctypes
        from ctypes import wintypes as win
        self._api = ctypes.WinDLL('kernel32', use_last_error=True)
        self._api.FindFirstChangeNotificationW.argtypes = [win.LPCWSTR, win.BOOL, win.DWORD]
        self._api.FindFirstChangeNotificationW.restype = win.HANDLE
        self._api.FindNextChangeNotification.argtypes = [win.HANDLE]
        self._api.FindCloseChangeNotification.argtypes = [win.HANDLE]
        self._api.WaitForSingleObject.argtypes = [win.HANDLE, win.DWORD]
        self._invalid = win.HANDLE(-1).value
        self._watches = {}
        self._last_check = float('-inf')
        super().__init__(config)

    def discover(self, bootstrap=False):
        if not bootstrap and self.now - self._last_check < DISCOVERY_SECONDS:
            return
        self._last_check = self.now
        roots = ([] if self.codex_only else self.claude_roots) + (self.codex_roots if self.codex_enabled else [])
        # Reconcile once a minute even if a filesystem misses a notification.
        scan = bootstrap or self.now - self.last_discovery >= 60
        for root in roots:
            watch = self._watches.get(root)
            if not root.is_dir():
                if watch is not None:
                    self._api.FindCloseChangeNotification(self._watches.pop(root))
                    scan = True
                continue
            if watch is None:
                # File and directory names, size, last write. Arm BEFORE enumeration.
                handle = self._api.FindFirstChangeNotificationW(str(root), True, 0x01 | 0x02 | 0x08 | 0x10)
                if handle and handle != self._invalid:
                    self._watches[root] = handle
                scan = True  # Unsupported filesystem: retain normal discovery.
                continue
            status = self._api.WaitForSingleObject(watch, 0)
            if status == 258:  # WAIT_TIMEOUT: no changes
                continue
            scan = True
            if status != 0 or not self._api.FindNextChangeNotification(watch):
                self._api.FindCloseChangeNotification(self._watches.pop(root))
        if scan:
            super().discover(bootstrap)

    def close(self):
        for watch in self._watches.values():
            self._api.FindCloseChangeNotification(watch)
        self._watches.clear()
        super().close()


class Meter:
    def __init__(self, now):
        self.received = ReceivedOutput(now, retention_seconds=600)
        self.groups = {key: ReceivedOutput(now, retention_seconds=600, workload=key)
                       for key in ('codex', 'cc_switch')}
        self.sequence = 0

    def frame(self, raw, now, wall):
        packet = validate_packet(raw)
        # Receipt metadata is projected independently from generation timing.
        receipts = []
        for item in raw.get('receipts', []):
            if (not isinstance(item.get('runtime'), str) or item.get('basis') not in ('native_log', 'codex_otel', 'proxy_elapsed')
                    or not isinstance(item.get('event_key'), str) or len(item['event_key']) > 256
                    or not isinstance(item.get('output_tokens'), int) or isinstance(item['output_tokens'], bool)
                    or not 0 < item['output_tokens'] < 2**63
                    or not isinstance(item.get('received_at'), (int, float))
                    or not math.isfinite(item['received_at']) or item['received_at'] > wall + 1):
                raise ValueError('Invalid receipt projection')
            receipts.append({key: item[key] for key in ('event_key', 'session_key', 'runtime', 'provider', 'model',
                                                       'basis', 'output_tokens', 'received_at')})
        packet['receipts'] = receipts
        packet['authoritative_sessions'] = raw.get('authoritative_sessions', [])
        states = {'Local': dict(packet=packet, received_at=now, error=None)}
        live = project_sources(states, now)
        self.received.receive(states, now)
        self.received.finish(live, now)
        for key, counter in self.groups.items():
            counter.receive(states, now)
            counter.finish(live['groups'][key], now)
        pace = self.received.average_snapshot(now)
        # Accounting happens before IPC/UI coalescing. Only completed seconds
        # become history; the live average already includes a current receipt.
        changes = [dict(second=row['start'], output_tokens=row['output_tokens'],
                        observed=row['observed'], partial=row['partial'])
                   for row in self.received.history_updates(now, wall)]
        group_changes = {key: {row['start']: row for row in counter.history_updates(now, wall)}
                         for key, counter in self.groups.items()}
        # Only a retroactive correction can require an unchanged sibling bin.
        for key, counter in self.groups.items():
            missing = {row['second'] for row in changes} - group_changes[key].keys()
            if missing:
                for bucket in counter.seconds.values():
                    if bucket.get('wall') in missing:
                        group_changes[key][bucket['wall']] = dict(output_tokens=bucket['tokens'],
                            observed=bucket['observed'], partial=bucket['partial'])
        for row in changes:
            row['codex_tokens'] = group_changes['codex'][row['second']]['output_tokens']
            row['cc_switch_tokens'] = group_changes['cc_switch'][row['second']]['output_tokens']
            row['observed_groups'] = sum(bit for key, bit in (('codex', 1), ('cc_switch', 2))
                                         if group_changes[key][row['second']]['observed'])
            row['partial_groups'] = sum(bit for key, bit in (('codex', 1), ('cc_switch', 2))
                                        if group_changes[key][row['second']]['partial'])
        groups = {}
        for key, counter in self.groups.items():
            group = live['groups'][key]; group_pace = counter.average_snapshot(now)
            groups[key] = dict(total_tps=group['total_tps'], average_tps=group['average_tps'],
                contributing_sessions=group['contributing_sessions'], coverage=group['status'],
                pending_count=len(group['pending_sessions']), pace_300_tps=group_pace['average_tps'],
                pace_300_tokens=group_pace['output_tokens'], pace_partial=group_pace['partial'])
        self.sequence += 1
        telemetry = raw.get('telemetry') or {}
        received_at = telemetry.get('last_received_at')
        batches = telemetry.get('diagnostics', {}).get('export_batches_received', 0)
        if (received_at is not None and (not isinstance(received_at, (int, float))
                                        or not math.isfinite(received_at) or not 0 <= received_at <= wall + 1)):
            raise ValueError('Invalid telemetry receipt timestamp')
        if not isinstance(batches, int) or isinstance(batches, bool) or not 0 <= batches <= 2**53:
            raise ValueError('Invalid telemetry batch counter')
        return dict(version=1, sequence=self.sequence, sampled_at=wall,
                    total_tps=live['total_tps'], average_tps=live['average_tps'],
                    contributing_sessions=live['contributing_sessions'], pace_300_tps=pace['average_tps'],
                    pace_300_tokens=pace['output_tokens'], pace_partial=pace['partial'],
                    coverage=live['status'], issues=live['issues'], pending_count=len(live['pending_sessions']),
                    telemetry_received_at=received_at, telemetry_batches=batches,
                    groups=groups,
                    sessions=[dict(tps=s['tps'], provider=s['provider'], model=s['model'],
                                   workload='codex' if s['runtime']=='codex' else 'cc_switch') for s in live['sessions']],
                    receipt_changes=changes)


def run():
    stop = threading.Event()
    def controller():
        for line in sys.stdin:
            if line.strip() == 'quit':
                break
        stop.set()
    threading.Thread(target=controller, name='owy-controller', daemon=True).start()
    probe_class = WindowsProbe if sys.platform == 'win32' else Probe
    probe = probe_class(dict(collection_profile='all', codex_otel_port='4319', codex_activity_poll_seconds='5'))
    meter = Meter(time.monotonic())
    try:
        while not stop.is_set():
            started = time.monotonic()
            frame = meter.frame(probe.snapshot(), started, time.time())
            text = json.dumps(frame, separators=(',', ':'), allow_nan=False)
            if len(text.encode('utf-8')) > MAX_FRAME_BYTES:
                raise ValueError('Worker snapshot exceeds IPC bound')
            print(text, flush=True)
            stop.wait(max(0, 1 - (time.monotonic() - started)))
    except BrokenPipeError:
        stop.set()
    finally:
        probe.close()


if __name__ == '__main__':
    run()
