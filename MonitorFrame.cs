using System;
using System.Linq;
using SkiaSharp;

namespace AmosLikeBasic;

// A monitor round the game picture (SCREEN FRAME, CRT Settings). Each is drawn in the window's own
// pixels, so it is as sharp in a big window as in a small one, and it is laid out for the window:
// with the picture locked to 4:3 the monitor's glass is 4:3 and the monitor as big as fits, on a
// dark wall; without the lock the monitor fills the whole window and its glass takes the rest.
public abstract class MonitorFrame
{
    // As a program names it: "TV", or a picture file such as "Graphics/Frames/My.png"
    public abstract string File { get; }

    // Draws the monitor into window: under the picture, then picture(glass), then over it. The glass.
    public abstract SKRect Draw(SKCanvas canvas, SKRect window, bool lock43, Action<SKRect> picture);

    // The monitors that come with AMOS Like Basic: the name a program uses, and the name in CRT Settings
    public static readonly (string Name, string Title)[] BuiltIn =
    {
        ("C64", "C64 monitor"),
        ("Atari", "Atari monitor"),
        ("TV", "TV"),
        ("VGA", "VGA monitor"),
    };

    public static MonitorFrame? Named(string name)
    {
        var style = Styles.FirstOrDefault(s => s.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));
        return style == null ? null : new DrawnMonitor(style);
    }

    private static readonly MonitorStyle[] Styles =
    {
        new("C64", L: 10, R: 10, T: 9, B: 19, Bezel: 5, Tube: 1.6f, GlassRound: 3.5f, BodyRound: 3,
            Top: 0xFFD9CBB2, Bottom: 0xFFA8977C, BezelColour: 0xFF8C7B63, Details: DrawC64),
        new("Atari", L: 9, R: 9, T: 8, B: 17, Bezel: 4.5f, Tube: 1.6f, GlassRound: 5, BodyRound: 2.5f,
            Top: 0xFFD8D5CE, Bottom: 0xFFAEAAA2, BezelColour: 0xFF48484B, Details: DrawAtari),
        new("TV", L: 7, R: 38, T: 7, B: 9, Bezel: 3, Tube: 1.6f, GlassRound: 8, BodyRound: 2,
            Top: 0xFF6B4528, Bottom: 0xFF3A2414, BezelColour: 0xFF1C1C1D, Details: DrawTv, Wood: true),
        new("VGA", L: 7, R: 7, T: 7, B: 15, Bezel: 3.5f, Tube: 1.2f, GlassRound: 2, BodyRound: 2,
            Top: 0xFFEAE5D7, Bottom: 0xFFCBC4B1, BezelColour: 0xFFD3CCBA, Details: DrawVga),
    };

    // A drawn monitor: the case is L, R, T and B wide round the glass, in hundredths of the glass's
    // height when it is 4:3; the bezel is a darker frame Bezel wide round the glass, the tube's black
    // edge Tube wide inside it
    private sealed record MonitorStyle(string Name, float L, float R, float T, float B, float Bezel, float Tube,
        float GlassRound, float BodyRound, uint Top, uint Bottom, uint BezelColour,
        Action<SKCanvas, Parts> Details, bool Wood = false);

    // Where the parts of a monitor are, in the window's pixels; G is a hundredth of the glass's height
    private sealed record Parts(SKRect Body, SKRect Bezel, SKRect Tube, SKRect Glass, float G);

    private sealed class DrawnMonitor : MonitorFrame
    {
        private readonly MonitorStyle _s;
        private SKPicture? _under, _over;
        private (SKRect window, bool lock43) _drawnFor;
        private SKRect _glass;
        private float _g;

        public DrawnMonitor(MonitorStyle style) => _s = style;
        public override string File => _s.Name;

        public override SKRect Draw(SKCanvas canvas, SKRect window, bool lock43, Action<SKRect> picture)
        {
            if (_under == null || _drawnFor != (window, lock43))
            {
                _under?.Dispose(); _over?.Dispose();
                var p = Layout(window, lock43);
                _glass = p.Glass;
                _g = p.G;
                using (var rec = new SKPictureRecorder())
                {
                    DrawUnder(rec.BeginRecording(window), window, p, lock43);
                    _under = rec.EndRecording();
                }
                using (var rec = new SKPictureRecorder())
                {
                    DrawOver(rec.BeginRecording(window), p);
                    _over = rec.EndRecording();
                }
                _drawnFor = (window, lock43);
            }
            canvas.DrawPicture(_under);
            canvas.Save();
            float round = _s.GlassRound * _g;
            using (var clip = new SKPath())
            {
                clip.AddRoundRect(_glass, round, round);
                canvas.ClipPath(clip, antialias: true);
            }
            picture(_glass);
            canvas.Restore();
            canvas.DrawPicture(_over);
            return _glass;
        }

        private Parts Layout(SKRect window, bool lock43)
        {
            const float gw43 = 400f / 3;
            float g = Math.Min(window.Width / (gw43 + _s.L + _s.R), window.Height / (100 + _s.T + _s.B));
            SKRect body;
            if (lock43)
            {
                float bw = (gw43 + _s.L + _s.R) * g, bh = (100 + _s.T + _s.B) * g;
                body = SKRect.Create(window.MidX - bw / 2, window.MidY - bh / 2, bw, bh);
            }
            else body = window;
            var glass = new SKRect(body.Left + _s.L * g, body.Top + _s.T * g, body.Right - _s.R * g, body.Bottom - _s.B * g);
            var tube = Grow(glass, _s.Tube * g);
            var bezel = Grow(glass, _s.Bezel * g);
            return new Parts(body, bezel, tube, glass, g);
        }

        private void DrawUnder(SKCanvas c, SKRect window, Parts p, bool lock43)
        {
            float g = p.G;
            if (lock43)
            {
                // A dark wall, and the monitor's shadow on it
                using var wall = new SKPaint
                {
                    Shader = SKShader.CreateRadialGradient(new SKPoint(window.MidX, window.MidY),
                        Math.Max(window.Width, window.Height) * 0.75f,
                        new[] { new SKColor(0x2A, 0x2A, 0x2F), new SKColor(0x0A, 0x0A, 0x0C) }, SKShaderTileMode.Clamp)
                };
                c.DrawRect(window, wall);
                using var shadow = new SKPaint
                {
                    Color = new SKColor(0, 0, 0, 170), IsAntialias = true,
                    MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 2.5f * g)
                };
                var sh = p.Body; sh.Offset(0, 1.5f * g);
                c.DrawRoundRect(sh, _s.BodyRound * g, _s.BodyRound * g, shadow);
            }

            // The case, lit from above
            float br = lock43 ? _s.BodyRound * g : 0;
            using (var body = new SKPaint
                   {
                       IsAntialias = true,
                       Shader = SKShader.CreateLinearGradient(new SKPoint(0, p.Body.Top), new SKPoint(0, p.Body.Bottom),
                           new[] { new SKColor(_s.Top), new SKColor(_s.Bottom) }, SKShaderTileMode.Clamp)
                   })
                c.DrawRoundRect(p.Body, br, br, body);
            if (_s.Wood) DrawWoodGrain(c, p.Body, g);
            using (var edge = new SKPaint
                   {
                       IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = Math.Max(1, 0.35f * g),
                       Shader = SKShader.CreateLinearGradient(new SKPoint(0, p.Body.Top), new SKPoint(0, p.Body.Bottom),
                           new[] { new SKColor(255, 255, 255, 110), new SKColor(255, 255, 255, 0), new SKColor(0, 0, 0, 90) },
                           new[] { 0f, 0.5f, 1f }, SKShaderTileMode.Clamp)
                   })
                c.DrawRoundRect(Grow(p.Body, -0.2f * g), br, br, edge);

            // The bezel, set into the case
            float bezelRound = (_s.GlassRound + _s.Bezel) * g * 0.8f;
            using (var bezel = new SKPaint { IsAntialias = true, Color = new SKColor(_s.BezelColour) })
                c.DrawRoundRect(p.Bezel, bezelRound, bezelRound, bezel);
            Bevel(c, p.Bezel, bezelRound, 0.7f * g, sunk: true);

            // The tube's black edge round the glass
            float tubeRound = (_s.GlassRound + _s.Tube) * g;
            using (var tube = new SKPaint { IsAntialias = true, Color = new SKColor(0x0B, 0x0B, 0x0C) })
                c.DrawRoundRect(p.Tube, tubeRound, tubeRound, tube);

            _s.Details(c, p);
        }

        private void DrawOver(SKCanvas c, Parts p)
        {
            float g = p.G, gr = _s.GlassRound * g;
            using var glassPath = new SKPath();
            glassPath.AddRoundRect(p.Glass, gr, gr);

            // A sharp black edge where the glass meets the tube, over the picture's soft edge
            using (var rim = new SKPaint
                   {
                       IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = Math.Max(1.5f, 0.6f * g),
                       Color = new SKColor(0x0B, 0x0B, 0x0C)
                   })
                c.DrawRoundRect(p.Glass, gr, gr, rim);

            // The glass: darker towards its edges, and a faint light on it
            c.Save();
            c.ClipPath(glassPath, antialias: true);
            using (var shade = new SKPaint
                   {
                       IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 3 * g,
                       Color = new SKColor(0, 0, 0, 120), MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 1.6f * g)
                   })
                c.DrawRoundRect(p.Glass, gr, gr, shade);
            using (var shine = new SKPaint
                   {
                       Shader = SKShader.CreateRadialGradient(
                           new SKPoint(p.Glass.Left + p.Glass.Width * 0.28f, p.Glass.Top + p.Glass.Height * 0.12f),
                           p.Glass.Width * 0.55f,
                           new[] { new SKColor(255, 255, 255, 26), new SKColor(255, 255, 255, 0) }, SKShaderTileMode.Clamp)
                   })
                c.DrawRect(p.Glass, shine);
            c.Restore();
        }
    }

    // ----- The monitors' own parts -----

    private static void DrawC64(SKCanvas c, Parts p)
    {
        float g = p.G;
        // A panel along the bottom with a speaker, the power switch and its light
        var panel = new SKRect(p.Bezel.Left, p.Bezel.Bottom + 3.5f * g, p.Bezel.Right, p.Body.Bottom - 3.5f * g);
        if (panel.Height < 3 * g) return;
        Fill(c, panel, 1.2f * g, 0xFF9C8B72);
        Bevel(c, panel, 1.2f * g, 0.5f * g, sunk: true);
        Slits(c, new SKRect(panel.Left + 4 * g, panel.Top + 2 * g, panel.Left + 30 * g, panel.Bottom - 2 * g), 0.9f * g, 2.2f * g, vertical: true);
        Label(c, "COLOR MONITOR", panel.MidX, panel.MidY, 3.2f * g, new SKColor(0x5A, 0x4C, 0x3B));
        var button = SKRect.Create(panel.Right - 14 * g, panel.MidY - 2.2f * g, 8 * g, 4.4f * g);
        Fill(c, button, 0.8f * g, 0xFFC9BCA5);
        Bevel(c, button, 0.8f * g, 0.4f * g, sunk: false);
        Led(c, panel.Right - 19 * g, panel.MidY, 1.1f * g, new SKColor(0xFF, 0x30, 0x20));
    }

    private static void DrawAtari(SKCanvas c, Parts p)
    {
        float g = p.G;
        float top = p.Bezel.Bottom + 3 * g, bottom = p.Body.Bottom - 3 * g;
        if (bottom - top < 3 * g) return;
        // Two knobs to the left, the speaker's slots to the right and the power light in between
        float y = (top + bottom) / 2;
        Knob(c, p.Bezel.Left + 5 * g, y, 2.6f * g, 0xFF5A5A5E);
        Knob(c, p.Bezel.Left + 12 * g, y, 2.6f * g, 0xFF5A5A5E);
        Led(c, p.Bezel.Left + 19 * g, y, 0.9f * g, new SKColor(0xFF, 0x40, 0x30));
        Label(c, "COLOR MONITOR", p.Body.MidX, y, 3f * g, new SKColor(0x6E, 0x6B, 0x66));
        Slits(c, new SKRect(p.Bezel.Right - 34 * g, top + 0.5f * g, p.Bezel.Right, bottom - 0.5f * g), 0.9f * g, 2f * g, vertical: false);
    }

    private static void DrawTv(SKCanvas c, Parts p)
    {
        float g = p.G;
        // A chrome trim round the screen
        float round = 10 * g * 0.8f;
        using (var trim = new SKPaint
               {
                   IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 0.9f * g,
                   Shader = SKShader.CreateLinearGradient(new SKPoint(0, p.Bezel.Top), new SKPoint(0, p.Bezel.Bottom),
                       new[] { new SKColor(0xF0, 0xF0, 0xF0), new SKColor(0x80, 0x80, 0x84), new SKColor(0xD0, 0xD0, 0xD4) },
                       null, SKShaderTileMode.Clamp)
               })
            c.DrawRoundRect(p.Bezel, round, round, trim);

        // The control panel at the right: a channel dial, a volume knob and the speaker
        var panel = new SKRect(p.Bezel.Right + 4 * g, p.Bezel.Top, p.Body.Right - 4 * g, p.Bezel.Bottom);
        if (panel.Width < 8 * g) return;
        using (var metal = new SKPaint
               {
                   IsAntialias = true,
                   Shader = SKShader.CreateLinearGradient(new SKPoint(panel.Left, 0), new SKPoint(panel.Right, 0),
                       new[] { new SKColor(0x8E, 0x8E, 0x92), new SKColor(0xC4, 0xC4, 0xC8), new SKColor(0x88, 0x88, 0x8C) },
                       null, SKShaderTileMode.Clamp)
               })
            c.DrawRoundRect(panel, 1.5f * g, 1.5f * g, metal);
        Bevel(c, panel, 1.5f * g, 0.5f * g, sunk: true);
        float r = Math.Min(panel.Width * 0.32f, 11 * g);
        Dial(c, panel.MidX, panel.Top + r + 4 * g, r);
        Knob(c, panel.MidX, panel.Top + 2 * r + 8 * g + r * 0.55f, r * 0.55f, 0xFF2A2A2C);
        float grilleTop = panel.Top + 2 * r + 12 * g + r * 1.1f;
        if (panel.Bottom - 4 * g > grilleTop + 4 * g)
        {
            var grille = new SKRect(panel.Left + 3 * g, grilleTop, panel.Right - 3 * g, panel.Bottom - 4 * g);
            Fill(c, grille, 1 * g, 0xFF2B2B2D);
            Slits(c, Grow(grille, -1.2f * g), 0.7f * g, 1.6f * g, vertical: false, colour: 0xFF111112);
        }
    }

    private static void DrawVga(SKCanvas c, Parts p)
    {
        float g = p.G;
        float top = p.Bezel.Bottom + 3 * g, bottom = p.Body.Bottom - 3 * g;
        if (bottom - top < 3 * g) return;
        float y = (top + bottom) / 2;
        // A badge to the left, the buttons for the picture, the light and the power button to the right
        var badge = SKRect.Create(p.Bezel.Left + 2 * g, y - 2.2f * g, 18 * g, 4.4f * g);
        Fill(c, badge, 0.6f * g, 0xFF55545A);
        Label(c, "VGA", badge.MidX, badge.MidY, 3f * g, new SKColor(0xE8, 0xE4, 0xD8));
        float x = p.Bezel.Right - 24 * g;
        for (int i = 0; i < 4; i++)
        {
            var b = SKRect.Create(x - i * 6 * g, y - 1.2f * g, 4.2f * g, 2.4f * g);
            Fill(c, b, 0.5f * g, 0xFFD9D2C1);
            Bevel(c, b, 0.5f * g, 0.3f * g, sunk: false);
        }
        Led(c, p.Bezel.Right - 13 * g, y, 0.8f * g, new SKColor(0x40, 0xFF, 0x50));
        var power = SKRect.Create(p.Bezel.Right - 9 * g, y - 2.2f * g, 8 * g, 4.4f * g);
        Fill(c, power, 0.8f * g, 0xFFD9D2C1);
        Bevel(c, power, 0.8f * g, 0.4f * g, sunk: false);
    }

    // ----- Drawing help -----

    private static SKRect Grow(SKRect r, float by) => new(r.Left - by, r.Top - by, r.Right + by, r.Bottom + by);

    private static void Fill(SKCanvas c, SKRect r, float round, uint colour)
    {
        using var paint = new SKPaint { IsAntialias = true, Color = new SKColor(colour) };
        c.DrawRoundRect(r, round, round, paint);
    }

    // A dark and a light edge: sunk into the case (dark at the top), or standing out of it
    private static void Bevel(SKCanvas c, SKRect r, float round, float width, bool sunk)
    {
        var dark = new SKColor(0, 0, 0, 120);
        var light = new SKColor(255, 255, 255, 110);
        using var paint = new SKPaint
        {
            IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = Math.Max(1, width),
            Shader = SKShader.CreateLinearGradient(new SKPoint(0, r.Top), new SKPoint(0, r.Bottom),
                sunk ? new[] { dark, light } : new[] { light, dark }, SKShaderTileMode.Clamp)
        };
        c.DrawRoundRect(Grow(r, -width / 2), round, round, paint);
    }

    private static void Slits(SKCanvas c, SKRect r, float width, float step, bool vertical, uint colour = 0x00000000)
    {
        if (r.Width <= 0 || r.Height <= 0) return;
        using var paint = new SKPaint
        {
            IsAntialias = true, StrokeCap = SKStrokeCap.Round, StrokeWidth = width, Style = SKPaintStyle.Stroke,
            Color = colour == 0 ? new SKColor(0, 0, 0, 105) : new SKColor(colour)
        };
        using var lit = new SKPaint
        {
            IsAntialias = true, StrokeCap = SKStrokeCap.Round, StrokeWidth = width * 0.5f, Style = SKPaintStyle.Stroke,
            Color = new SKColor(255, 255, 255, colour == 0 ? (byte)70 : (byte)25)
        };
        if (vertical)
            for (float x = r.Left + width; x < r.Right - width / 2; x += step)
            {
                c.DrawLine(x, r.Top + width, x, r.Bottom - width, paint);
                c.DrawLine(x + width * 0.75f, r.Top + width, x + width * 0.75f, r.Bottom - width, lit);
            }
        else
            for (float y = r.Top + width; y < r.Bottom - width / 2; y += step)
            {
                c.DrawLine(r.Left + width, y, r.Right - width, y, paint);
                c.DrawLine(r.Left + width, y + width * 0.75f, r.Right - width, y + width * 0.75f, lit);
            }
    }

    private static void Led(SKCanvas c, float x, float y, float r, SKColor colour)
    {
        using var glow = new SKPaint
        {
            IsAntialias = true,
            Shader = SKShader.CreateRadialGradient(new SKPoint(x, y), r * 3,
                new[] { colour.WithAlpha(110), colour.WithAlpha(0) }, SKShaderTileMode.Clamp)
        };
        c.DrawCircle(x, y, r * 3, glow);
        using var led = new SKPaint
        {
            IsAntialias = true,
            Shader = SKShader.CreateRadialGradient(new SKPoint(x - r * 0.3f, y - r * 0.3f), r,
                new[] { SKColors.White, colour, colour.WithAlpha(255) }, new[] { 0f, 0.5f, 1f }, SKShaderTileMode.Clamp)
        };
        c.DrawCircle(x, y, r, led);
    }

    private static void Knob(SKCanvas c, float x, float y, float r, uint colour)
    {
        using var shadow = new SKPaint
        {
            IsAntialias = true, Color = new SKColor(0, 0, 0, 90), MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, r * 0.15f)
        };
        c.DrawCircle(x + r * 0.08f, y + r * 0.15f, r, shadow);
        var baseColour = new SKColor(colour);
        using var knob = new SKPaint
        {
            IsAntialias = true,
            Shader = SKShader.CreateLinearGradient(new SKPoint(x, y - r), new SKPoint(x, y + r),
                new[] { Lighter(baseColour, 60), baseColour, Lighter(baseColour, -30) }, null, SKShaderTileMode.Clamp)
        };
        c.DrawCircle(x, y, r, knob);
        using var mark = new SKPaint { IsAntialias = true, StrokeWidth = Math.Max(1, r * 0.12f), StrokeCap = SKStrokeCap.Round, Color = new SKColor(255, 255, 255, 150) };
        c.DrawLine(x, y - r * 0.85f, x, y - r * 0.45f, mark);
    }

    private static void Dial(SKCanvas c, float x, float y, float r)
    {
        using var ring = new SKPaint { IsAntialias = true, Color = new SKColor(0x22, 0x22, 0x24) };
        c.DrawCircle(x, y, r, ring);
        using var ticks = new SKPaint { IsAntialias = true, StrokeWidth = Math.Max(1, r * 0.04f), Color = new SKColor(0xE0, 0xE0, 0xE0) };
        for (int i = 0; i < 12; i++)
        {
            double a = i * Math.PI / 6;
            float sx = (float)Math.Sin(a), cy = (float)-Math.Cos(a);
            c.DrawLine(x + sx * r * 0.82f, y + cy * r * 0.82f, x + sx * r * 0.95f, y + cy * r * 0.95f, ticks);
        }
        Knob(c, x, y, r * 0.66f, 0xFF3A3A3D);
    }

    private static void Label(SKCanvas c, string text, float x, float y, float size, SKColor colour)
    {
        using var font = new SKFont(SKTypeface.FromFamilyName("Helvetica", SKFontStyle.Bold) ?? SKTypeface.Default, size)
        {
            Edging = SKFontEdging.Antialias
        };
        using var paint = new SKPaint { IsAntialias = true, Color = colour };
        float w = font.MeasureText(text);
        using var light = new SKPaint { IsAntialias = true, Color = new SKColor(255, 255, 255, 70) };
        c.DrawText(text, x - w / 2, y + size * 0.36f + size * 0.06f, font, light);
        c.DrawText(text, x - w / 2, y + size * 0.36f, font, paint);
    }

    // Wood: streaks along the case, always the same
    private static void DrawWoodGrain(SKCanvas c, SKRect body, float g)
    {
        var random = new Random(1984);
        c.Save();
        c.ClipRect(body);
        using var paint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke };
        int lines = (int)Math.Clamp(body.Height / (0.9f * g), 10, 400);
        for (int i = 0; i < lines; i++)
        {
            float y = body.Top + (float)random.NextDouble() * body.Height;
            float wave = (float)(random.NextDouble() * 1.5 + 0.3) * g;
            bool dark = random.NextDouble() < 0.65;
            paint.StrokeWidth = (float)(random.NextDouble() * 0.5 + 0.15) * g;
            paint.Color = dark ? new SKColor(0x20, 0x10, 0x05, (byte)random.Next(25, 70)) : new SKColor(0xC0, 0x8A, 0x55, (byte)random.Next(10, 35));
            using var path = new SKPath();
            path.MoveTo(body.Left, y);
            float phase = (float)random.NextDouble() * 6;
            for (float x = body.Left; x <= body.Right + 10 * g; x += 10 * g)
                path.LineTo(x, y + wave * (float)Math.Sin(phase + x / (37 * g)));
            c.DrawPath(path, paint);
        }
        c.Restore();
    }

    private static SKColor Lighter(SKColor c, int by) =>
        new((byte)Math.Clamp(c.Red + by, 0, 255), (byte)Math.Clamp(c.Green + by, 0, 255), (byte)Math.Clamp(c.Blue + by, 0, 255), c.Alpha);
}

// A monitor of your own: a picture with a see-through glass in its middle. Locked to 4:3, its
// plain sides are drawn wider or narrower so that the glass is 4:3, and it is as big as fits on a
// dark wall; without the lock the picture is stretched over the whole window, like the game.
public sealed class PictureMonitor : MonitorFrame
{
    public SKImage Image { get; }
    public SKRectI Glass { get; }
    private readonly string _file;
    private readonly int _l0, _l1, _r0, _r1;
    private static readonly SKSamplingOptions Smooth = new(SKCubicResampler.Mitchell);

    public PictureMonitor(SKImage image, SKRectI glass, string file, int l0, int l1, int r0, int r1)
    {
        Image = image; Glass = glass; _file = file;
        _l0 = l0; _l1 = l1; _r0 = r0; _r1 = r1;
    }

    public override string File => _file;

    public override SKRect Draw(SKCanvas canvas, SKRect window, bool lock43, Action<SKRect> picture)
    {
        if (!lock43)
        {
            float sx = window.Width / Image.Width, sy = window.Height / Image.Height;
            var glass = new SKRect(window.Left + Glass.Left * sx, window.Top + Glass.Top * sy,
                window.Left + Glass.Right * sx, window.Top + Glass.Bottom * sy);
            picture(glass);
            canvas.DrawImage(Image, new SKRect(0, 0, Image.Width, Image.Height), window, Smooth);
            return glass;
        }

        using (var wall = new SKPaint { Color = new SKColor(0x10, 0x10, 0x12) })
            canvas.DrawRect(window, wall);
        var (g, pieces) = Layout(window, 4, 3);
        picture(g);
        foreach (var (from, to) in pieces)
            canvas.DrawImage(Image, from, to, Smooth);
        return g;
    }

    // [L0, L1) and [R0, R1) are plain columns of the case left and right of the glass, all alike
    // from left to right (found by FindStretch), that can be drawn wider without it showing
    private bool CanStretch => _l1 > _l0 && _r1 > _r0;

    // Where the monitor goes in dest, with its glass of the shape w x h: the pieces of the picture
    // (from, to) and the glass. The middle of the monitor is made narrower and its plain sides wider;
    // a monitor with no plain sides is made narrower or lower as a whole instead.
    public (SKRect glass, (SKRect from, SKRect to)[] pieces) Layout(SKRect dest, int w, int h)
    {
        float iw = Image.Width, ih = Image.Height;
        float shape = (float)w / h, glassShape = (float)Glass.Width / Glass.Height;
        if (glassShape > shape && CanStretch)
        {
            float s = Math.Min(dest.Width / iw, dest.Height / ih), k = shape / glassShape;
            float left = dest.MidX - iw * s / 2, top = dest.MidY - ih * s / 2, bottom = top + ih * s;
            float extra = (_r0 - _l1) * s * (1 - k) / 2;
            float[] cuts = { 0, _l0, _l1, _r0, _r1, iw };
            float[] widths = { _l0 * s, (_l1 - _l0) * s + extra, (_r0 - _l1) * s * k, (_r1 - _r0) * s + extra, (iw - _r1) * s };
            var pieces = new (SKRect, SKRect)[5];
            float x = left;
            for (int i = 0; i < 5; i++)
            {
                pieces[i] = (new SKRect(cuts[i], 0, cuts[i + 1], ih), new SKRect(x, top, x + widths[i], bottom));
                x += widths[i];
            }
            float gx = pieces[2].Item2.Left + (Glass.Left - _l1) * s * k;
            return (new SKRect(gx, top + Glass.Top * s, gx + Glass.Width * s * k, top + Glass.Bottom * s), pieces);
        }

        float kx = glassShape > shape ? shape / glassShape : 1f;
        float ky = glassShape > shape ? 1f : glassShape / shape;
        float mw = iw * kx, mh = ih * ky;
        float sc = Math.Min(dest.Width / mw, dest.Height / mh);
        var monitor = SKRect.Create(dest.MidX - mw * sc / 2, dest.MidY - mh * sc / 2, mw * sc, mh * sc);
        float sx2 = kx * sc, sy2 = ky * sc;
        var glassRect = new SKRect(monitor.Left + Glass.Left * sx2, monitor.Top + Glass.Top * sy2,
            monitor.Left + Glass.Right * sx2, monitor.Top + Glass.Bottom * sy2);
        return (glassRect, new[] { (new SKRect(0, 0, iw, ih), monitor) });
    }

    // The longest run of columns in [from, to) where each column is like the next one all the way down
    public static (int, int) FindStretch(SKBitmap b, int from, int to)
    {
        bool Alike(int x)
        {
            for (int y = 0; y < b.Height; y++)
            {
                SKColor p = b.GetPixel(x, y), q = b.GetPixel(x + 1, y);
                if (Math.Abs(p.Red - q.Red) > 6 || Math.Abs(p.Green - q.Green) > 6 ||
                    Math.Abs(p.Blue - q.Blue) > 6 || Math.Abs(p.Alpha - q.Alpha) > 6) return false;
            }
            return true;
        }
        int best = 0, bestStart = 0, run = 0;
        for (int x = Math.Max(0, from); x < Math.Min(to, b.Width - 1); x++)
        {
            run = Alike(x) ? run + 1 : 0;
            if (run > best) { best = run; bestStart = x - run + 1; }
        }
        return best == 0 ? (0, 0) : (bestStart, bestStart + best + 1);
    }

    // The see-through part round the middle: from the middle outwards along its row and its column
    public static SKRectI? FindGlass(SKBitmap b)
    {
        bool Clear(int x, int y) => b.GetPixel(x, y).Alpha < 16;
        int cx = b.Width / 2, cy = b.Height / 2;
        if (!Clear(cx, cy)) return null;
        int l = cx, r = cx, t = cy, bo = cy;
        while (l > 0 && Clear(l - 1, cy)) l--;
        while (r < b.Width - 1 && Clear(r + 1, cy)) r++;
        while (t > 0 && Clear(cx, t - 1)) t--;
        while (bo < b.Height - 1 && Clear(cx, bo + 1)) bo++;
        return new SKRectI(l, t, r + 1, bo + 1);
    }
}
