// SPDX-License-Identifier: GPL-2.0-only
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace NekoDrop;

enum TrayReceiveState { Idle, Waiting, Receiving }

/// <summary>
/// The notification-area icon on Windows 11: the logo's laptop-and-phone mark
/// as a one-colour glyph like the system's own icons, white on a dark taskbar
/// and black on a light one (#207). Windows 10 keeps the coloured app icon.
/// </summary>
static class TrayGlyph
{
    /// <summary>Windows 11 (build 22000 and later) draws its own tray icons as glyphs.</summary>
    public static bool Wanted => Environment.OSVersion.Version.Build >= 22000;

    /// <summary>Whether the setting ("colour", "mono" or "auto") asks for the glyph.</summary>
    public static bool Chosen(string? setting) => setting switch
    {
        "mono" => true,
        "colour" => false,
        _ => Wanted,
    };

    /// <summary>The taskbar's own theme, which can differ from the apps' (SystemUsesLightTheme).</summary>
    public static bool TaskbarIsLight()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("SystemUsesLightTheme") is int v ? v == 1 : true;
    }

    /// <summary>The glyph at <paramref name="size"/> pixels in <paramref name="colour"/>, transparent elsewhere.</summary>
    internal static Bitmap Draw(int size, Color colour)
    {
        var bitmap = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.Clear(Color.Transparent);
            // The logo's devices on a 32-unit square: laptop with its foot on
            // the left, phone standing taller on the right.
            g.ScaleTransform(size / 32f, size / 32f);
            using var brush = new SolidBrush(colour);
            g.FillRectangle(brush, 1.5f, 8f, 17f, 12.5f);
            g.FillPolygon(brush, new PointF[] { new(0.5f, 20.5f), new(19.5f, 20.5f), new(21f, 24f), new(0f, 24f) });
            g.FillRectangle(brush, 20.5f, 6f, 10f, 18f);
        }
        // The screens are left open: alpha taken away by coverage, so their edges stay smooth.
        using var screens = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(screens))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.Clear(Color.Transparent);
            g.ScaleTransform(size / 32f, size / 32f);
            g.FillRectangle(Brushes.Black, 3.8f, 10.3f, 12.4f, 8f);
            g.FillRectangle(Brushes.Black, 22.8f, 8.3f, 5.4f, 13.4f);
        }
        for (var y = 0; y < size; y++)
            for (var x = 0; x < size; x++)
            {
                var cut = screens.GetPixel(x, y).A;
                if (cut == 0) continue;
                var p = bitmap.GetPixel(x, y);
                bitmap.SetPixel(x, y, Color.FromArgb(p.A * (255 - cut) / 255, p.R, p.G, p.B));
            }
        // The transfer ribbon runs across the open screens, dot to arrowhead.
        using (var g = Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.ScaleTransform(size / 32f, size / 32f);
            using var pen = new Pen(colour, 2.3f)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round,
                LineJoin = LineJoin.Round,
            };
            g.DrawBezier(pen, new PointF(6f, 17.5f), new PointF(9f, 11.5f), new PointF(12f, 10.5f), new PointF(15.5f, 14f));
            g.DrawBezier(pen, new PointF(15.5f, 14f), new PointF(17.5f, 16f), new PointF(19f, 17f), new PointF(21.5f, 15f));
            g.DrawBezier(pen, new PointF(21.5f, 15f), new PointF(23f, 13.8f), new PointF(24f, 12.5f), new PointF(25f, 11f));
            pen.Width = 1.9f;
            g.DrawLines(pen, new PointF[] { new(22.3f, 10.6f), new(25.8f, 11.2f), new(24.6f, 13.8f) });
            using var brush = new SolidBrush(colour);
            g.FillEllipse(brush, 4.6f, 16.1f, 2.8f, 2.8f);
        }
        return bitmap;
    }

    /// <summary>An icon for the notification area at the system's small-icon size.</summary>
    public static Icon Create(TrayReceiveState state, bool monochrome)
    {
        var size = Math.Max(16, System.Windows.Forms.SystemInformation.SmallIconSize.Width);
        Color? foreground = monochrome ? (TaskbarIsLight() ? Color.Black : Color.White) : null;
        using var bitmap = state == TrayReceiveState.Idle
            ? Draw(size, foreground ?? Color.White)
            : DrawReceiveState(size, state, foreground);
        var handle = bitmap.GetHicon();
        try
        {
            using var borrowed = Icon.FromHandle(handle);
            return (Icon)borrowed.Clone();
        }
        finally { DestroyIcon(handle); }
    }

    static Bitmap DrawReceiveState(int size, TrayReceiveState state, Color? monochrome)
    {
        var asset = state == TrayReceiveState.Waiting ? "tray-waiting.png" : "tray-receiving.png";
        using var stream = OpenAsset(asset);
        using var source = new Bitmap(stream);
        var bitmap = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            if (monochrome is null)
            {
                using var backgroundStream = OpenAsset("tray-background.png");
                using var background = new Bitmap(backgroundStream);
                g.DrawImage(background, new Rectangle(0, 0, size, size));
                // Fit the status mark inside the cream tile of the app icon.
                var inset = (int)Math.Round(size / 8.0, MidpointRounding.AwayFromZero);
                var innerSize = size - 2 * inset;
                g.DrawImage(source, new Rectangle(inset, inset, innerSize, innerSize));
            }
            else
                g.DrawImage(source, new Rectangle(0, 0, size, size));
        }
        if (monochrome is Color foreground)
        {
            // Single-colour mode keeps the ink devices and the saturated ribbon
            // and status dot, and cuts the near-white screens and symbols out.
            for (var y = 0; y < size; y++)
                for (var x = 0; x < size; x++)
                {
                    var pixel = bitmap.GetPixel(x, y);
                    var coverage = Math.Clamp(
                        Math.Max((0.85f - pixel.GetBrightness()) / 0.5f, pixel.GetSaturation() * 1.25f), 0, 1);
                    bitmap.SetPixel(x, y, Color.FromArgb((int)MathF.Round(pixel.A * coverage), foreground));
                }
        }
        return bitmap;
    }

    static Stream OpenAsset(string file) => typeof(TrayGlyph).Assembly.GetManifestResourceStream($"NekoDrop.Assets.{file}")
        ?? throw new FileNotFoundException("Tray image is missing", file);

    /// <summary>
    /// --tray-glyph-selftest [folder]: draws the glyph at the tray's sizes and checks
    /// that the device frames are filled, the screens open and the corners empty;
    /// with a folder, also writes each size as PNG to look at.
    /// </summary>
    public static int SelfTest(string? folder)
    {
        var failed = new List<string>();
        foreach (var size in new[] { 16, 20, 24, 32, 48 })
        {
            using var b = Draw(size, Color.White);
            int At(float x, float y) => b.GetPixel(Math.Min(size - 1, (int)(x * size / 32)), Math.Min(size - 1, (int)(y * size / 32))).A;
            if (At(10, 23) < 200) failed.Add($"{size}px: laptop foot not filled");
            if (At(2.5f, 14) < 120) failed.Add($"{size}px: laptop frame not filled");
            if (At(25.5f, 7) < 120) failed.Add($"{size}px: phone frame not filled");
            if (At(6, 12) > 100) failed.Add($"{size}px: laptop screen not open");
            if (At(25.5f, 19) > 100) failed.Add($"{size}px: phone screen not open");
            if (At(0, 0) != 0 || At(31, 0) != 0 || At(16, 1) != 0) failed.Add($"{size}px: corner or top not empty");
            if (folder is not null)
            {
                Directory.CreateDirectory(folder);
                b.Save(Path.Combine(folder, $"tray-{size}.png"), System.Drawing.Imaging.ImageFormat.Png);
            }
            foreach (var state in new[] { TrayReceiveState.Waiting, TrayReceiveState.Receiving })
            {
                using var coloured = DrawReceiveState(size, state, null);
                using var mono = DrawReceiveState(size, state, Color.White);
                var frame = coloured.GetPixel(size / 16, size / 2);
                bool Has(Bitmap bitmap, Func<Color, bool> match)
                {
                    for (var y = 0; y < size; y++)
                        for (var x = 0; x < size; x++)
                            if (match(bitmap.GetPixel(x, y))) return true;
                    return false;
                }
                // Cream tile, ink devices, and the state's dot colour (amber
                // while waiting, teal while receiving) must all survive.
                var dot = state == TrayReceiveState.Waiting
                    ? Has(coloured, p => p.A > 200 && p.R > 190 && p.G is > 110 and < 210 && p.B < 110)
                    : Has(coloured, p => p.A > 200 && p.R < 120 && p.G > 140 && p.B > 90);
                var ink = Has(coloured, p => p.A > 200 && p.GetBrightness() < 0.25f);
                if (frame.A < 230 || frame.R <= frame.B || !dot || !ink || coloured.GetPixel(0, 0).A > 40)
                    failed.Add($"{size}px: {state} icon has lost contrast or transparency");
                if (mono.GetPixel(size * 5 / 16, size * 16 / 25).A < 200 ||
                    mono.GetPixel(size * 5 / 32, size * 9 / 25).A > 100)
                    failed.Add($"{size}px: {state} mark is unclear in monochrome");
                if (folder is not null)
                    coloured.Save(Path.Combine(folder, $"tray-{state.ToString().ToLowerInvariant()}-{size}.png"), System.Drawing.Imaging.ImageFormat.Png);
            }
        }
        L.Use("en");
        var first = new Request { Id = "one", Sender = "Phone", Model = "", What = "a file" };
        var second = new Request { Id = "two", Sender = "Other phone", Model = "", What = "a file", Receiving = true };
        void Check(Request[] requests, TrayReceiveState state, string label)
        {
            if (App.TrayReceiveStatus(requests, "ready") != (state, label)) failed.Add($"wrong tooltip or badge for {state}: {label}");
        }
        Check([], TrayReceiveState.Idle, MainWindow.Status("ready").Label);
        Check([first], TrayReceiveState.Waiting, L.T("req.waiting"));
        first.Receiving = true;
        Check([first], TrayReceiveState.Receiving, L.T("req.receiving"));
        first.ReceiveProgressKnown = true;
        first.Progress = 0.42;
        Check([first], TrayReceiveState.Receiving, L.F("req.receivingPct", 0.42));
        Check([first, second], TrayReceiveState.Receiving, L.T("req.receiving"));
        Check([second], TrayReceiveState.Receiving, L.T("req.receiving"));
        Check([], TrayReceiveState.Idle, MainWindow.Status("ready").Label);
        if (App.TrayReceiveStatus([], "off") != (TrayReceiveState.Idle, "") || App.TrayHoverText("") != "nekodrop")
            failed.Add("disabling AirDrop must not make the whole tray app look paused");
        if (App.TrayReceiveStatus([second], "off") != (TrayReceiveState.Receiving, L.T("req.receiving")))
            failed.Add("other protocols still show their receive activity when AirDrop is off");
        if (!App.TrayRefreshDue(true, true, 100, 0) || !App.TrayRefreshDue(false, false, 100, 0) ||
            App.TrayRefreshDue(false, true, 900, 0) || !App.TrayRefreshDue(false, true, 1000, 0))
            failed.Add("progress events must refresh the tray at most once a second, state changes at once");
        foreach (var f in failed) Console.Error.WriteLine("FAIL " + f);
        Console.WriteLine(failed.Count == 0 ? "Tray glyph and receive status self-test passed (5 sizes)." : $"Tray glyph self-test: {failed.Count} failures.");
        return failed.Count == 0 ? 0 : 1;
    }

    [DllImport("user32.dll")]
    static extern bool DestroyIcon(IntPtr handle);
}
