"""Build a small first-party payload plus a hash-pinned vendor download map."""
import argparse
import base64
import hashlib
import json
from pathlib import Path
import zipfile


def digest(data):
    return hashlib.sha256(data).hexdigest()


def read_json(path):
    return json.loads(path.read_bytes())


def sources(root, cache, arch):
    # Only search the reviewed dependency set. Runtime packs are pinned by
    # the SDK and are not listed in the application's NuGet lock file.
    packs = read_json(root / 'licenses/nuget-dependencies.json')['packages']
    for item in packs + [
        {'id': 'microsoft.windows.sdk.net.ref', 'version': '10.0.26100.57'},
        {'id': 'microsoft.netcore.app.runtime.win-' + arch, 'version': '10.0.12'},
        {'id': 'microsoft.windowsdesktop.app.runtime.win-' + arch, 'version': '10.0.12'},
    ]:
        name, version = item['id'].lower(), item['version']
        if item.get('role') == 'build-only' or name == 'microsoft.windowsappsdk.runtime':
            continue
        path = Path(name, version, f'{name}.{version}.nupkg')
        yield cache / path, 'https://api.nuget.org/v3-flatcontainer/' + path.as_posix()


def make_payload(root, cache, out, version):
    rid = read_json(root / 'release-info.json')['target']
    arch = {'win-x64': 'x64', 'win-arm64': 'arm64'}[rid]
    files = {f['file'].replace('\\', '/'): f['sha256'] for f in read_json(root / 'manifest.json')}
    files['manifest.json'] = digest((root / 'manifest.json').read_bytes())
    local = {'OWY.exe', 'OWY.dll', 'OWY.Hardware.dll', 'OWY.Core.dll', 'OWY.Taskbar.dll',
             'OWY.deps.json', 'OWY.runtimeconfig.json', 'OWY.pri', 'App.xbf',
             'OWY-source.zip', 'manifest.json', 'release-info.json', 'install.ps1', 'release.ps1',
             'LICENSE', 'LICENSE-EXCEPTION', 'COPYRIGHT', 'python/python313._pth', 'python/LICENSE.txt'}
    embedded = {p for p in files if p in local or p.endswith('.md') or
                p.startswith(('worker/', 'docs/', 'licenses/', 'assets/'))}
    python = {p: p[7:] for p in files if p.startswith('python/') and p not in embedded}
    py_arch = 'amd64' if arch == 'x64' else arch
    py_hash = {'x64': 'kdgowto6AptBaZ6RhnSgyzecAs8g2rnFATBohfg3QCo=',
               'arm64': 'y6OSvVx67WiybRtSOCLMPYCALAhUgd/eeSYuv8cXnSY='}
    downloads = [dict(url=f'https://www.python.org/ftp/python/3.13.9/python-3.13.9-embed-{py_arch}.zip',
                      hash=base64.b64decode(py_hash[arch]).hex(), entries=python)]
    pending = set(files).difference(embedded, python)
    # Match bytes rather than guessing which framework or RID the SDK chose.
    for path, url in sources(root, cache, arch):
        wanted = {(Path(p).name.lower(), files[p]): [] for p in pending}
        for p in sorted(pending):
            wanted[Path(p).name.lower(), files[p]].append(p)
        names = {key[0] for key in wanted}
        entries = {}
        with zipfile.ZipFile(path) as z:
            for entry in z.infolist():
                name = Path(entry.filename).name.lower()
                if name in names:
                    for p in wanted.pop((name, digest(z.read(entry))), []):
                        entries[p] = entry.filename
                        pending.remove(p)
        if entries:
            downloads.append(dict(url=url, hash=digest(path.read_bytes()), entries=entries))
    if pending:
        raise ValueError(f'Unmapped runtime files: {sorted(pending)}')
    with zipfile.ZipFile(out, 'x', zipfile.ZIP_DEFLATED) as z:
        for name in sorted(embedded):
            data = (root / name).read_bytes()
            if digest(data) != files[name]:
                raise ValueError(f'Changed input: {name}')
            z.writestr(name, data)
        z.writestr('setup.json', json.dumps(dict(version=version, arch=arch, files=files,
                                                 downloads=downloads), sort_keys=True))
    print(rid, len(files), 'installed files,', len(downloads), 'vendor packages')


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('package', type=Path)
    parser.add_argument('cache', type=Path)
    parser.add_argument('output', type=Path)
    parser.add_argument('version')
    args = parser.parse_args()
    make_payload(args.package, args.cache, args.output, args.version)
