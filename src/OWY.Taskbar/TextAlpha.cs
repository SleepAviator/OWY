namespace OWY.Taskbar;

internal static class TextAlpha
{
    public static void Apply(Span<uint> pixels,uint colour)
    {
        uint red=colour&255,green=(colour>>8)&255,blue=(colour>>16)&255;
        for(int i=0;i<pixels.Length;i++)
        {
            uint coverage=((pixels[i]&255)+((pixels[i]>>8)&255)+((pixels[i]>>16)&255))/3;
            // Zero-alpha and colour-key pixels pass input through. Alpha 1
            // keeps every background pixel in OWY's hitbox while remaining
            // visually transparent (0.4%). Glyphs retain smooth alpha edges.
            pixels[i]=coverage==0?0x01000000:(coverage<<24)|((red*coverage/255)<<16)|((green*coverage/255)<<8)|(blue*coverage/255);
        }
    }
}
