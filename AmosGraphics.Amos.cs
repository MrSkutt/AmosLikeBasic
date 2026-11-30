using System;

namespace AmosLikeBasic;

public sealed partial class AmosGraphics
{
    // AMOS mode: one AMOS screen, already turned into colours (0xAARRGGBB, opaque or fully see-through),
    // written straight into the bitmap of a layer that is being drawn
    internal void AmosWriteLayer(int layer, uint[] pixels, int w, int h)
    {
        int saved = _currentScreen;
        SetDrawingScreen(layer);
        var bmp = GetActiveScreen();
        _currentScreen = saved;
        using var fb = bmp.Lock();
        int bw = Math.Min(w, fb.Size.Width), bh = Math.Min(h, fb.Size.Height);
        unsafe
        {
            for (int y = 0; y < bh; y++)
            {
                uint* row = (uint*)((byte*)fb.Address + y * fb.RowBytes);
                fixed (uint* src = &pixels[y * w])
                    Buffer.MemoryCopy(src, row, bw * 4, bw * 4);
            }
        }
    }
}
