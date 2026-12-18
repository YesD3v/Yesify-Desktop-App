// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using Yesify.Services;

namespace Yesify;

/// <summary>
/// Loads cover images off the UI thread: downloads (or reads, for local files) the bytes, decodes them at
/// the size they're shown at, and only then hands the finished picture to the Image. WPF's own lazy web
/// loading with a reduced decode size can lay the image out with the wrong dimensions first, which showed
/// up as a zoomed-in top-left corner of the cover.
/// <para>Downloaded covers are kept on disk, so a cover is only ever downloaded once: lists and Home fill in
/// straight away the next time, and without a connection.</para>
/// <para>Use <c>local:AsyncImage.Url</c> on an Image, or <c>local:AsyncImage.BackgroundUrl</c> on a Border
/// (fills it like a cover), with <c>local:AsyncImage.Width</c> as the decode width in pixels.</para>
/// </summary>
public static class AsyncImage
{
    /// <summary>The cover files are trimmed back to this once they pass <see cref="DiskLimitBytes"/>.</summary>
    private const long DiskTargetBytes = 120L * 1024 * 1024;
    private const long DiskLimitBytes = 160L * 1024 * 1024;

    private static readonly string DiskDir = Path.Combine(Storage.LocalDir, "covers");
    private static readonly HttpClient Http = Net.Client(20);
    /// <summary>
    /// Decoded covers, least recently used dropped first once they pass <see cref="CacheBytes"/>. (It used
    /// to keep up to 800 of any size, which could hold hundreds of MB of pictures nobody was looking at.)
    /// Covers on screen stay alive through the elements showing them, whatever the cache drops.
    /// </summary>
    private static readonly Dictionary<string, (ImageSource Image, LinkedListNode<string> Node, long Bytes)> Cache = new();
    private static readonly LinkedList<string> Recent = new();
    private static long _cacheBytes;
    private const long CacheBytes = 16L * 1024 * 1024;
    private static readonly Dictionary<string, Task<ImageSource?>> Loading = new();
    private static readonly Duration FadeIn = new(TimeSpan.FromMilliseconds(180));
    private static bool _diskReady;

    public static readonly DependencyProperty UrlProperty = DependencyProperty.RegisterAttached(
        "Url", typeof(string), typeof(AsyncImage), new PropertyMetadata(null, OnSourceChanged));

    public static readonly DependencyProperty BackgroundUrlProperty = DependencyProperty.RegisterAttached(
        "BackgroundUrl", typeof(string), typeof(AsyncImage), new PropertyMetadata(null, OnSourceChanged));

    public static readonly DependencyProperty WidthProperty = DependencyProperty.RegisterAttached(
        "Width", typeof(int), typeof(AsyncImage), new PropertyMetadata(300, OnSourceChanged));

    public static string? GetUrl(DependencyObject d) => (string?)d.GetValue(UrlProperty);
    public static void SetUrl(DependencyObject d, string? value) => d.SetValue(UrlProperty, value);
    public static string? GetBackgroundUrl(DependencyObject d) => (string?)d.GetValue(BackgroundUrlProperty);
    public static void SetBackgroundUrl(DependencyObject d, string? value) => d.SetValue(BackgroundUrlProperty, value);
    /// <summary>
    /// Keep showing the previous picture until the new one is ready, then swap it in place with no fade.
    /// For the big cinema cover: blanking and fading in on every skip looked like a jump.
    /// </summary>
    public static readonly DependencyProperty SwapInPlaceProperty = DependencyProperty.RegisterAttached(
        "SwapInPlace", typeof(bool), typeof(AsyncImage), new PropertyMetadata(false));

    public static bool GetSwapInPlace(DependencyObject d) => (bool)d.GetValue(SwapInPlaceProperty);
    public static void SetSwapInPlace(DependencyObject d, bool value) => d.SetValue(SwapInPlaceProperty, value);

    /// <summary>
    /// Out of sight for now: pictures under an element that's held aren't loaded until it's let go. Set by
    /// <see cref="OneRowPanel"/> on the tiles that don't fit in the window.
    /// </summary>
    public static readonly DependencyProperty HoldProperty = DependencyProperty.RegisterAttached(
        "Hold", typeof(bool), typeof(AsyncImage), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits, OnHoldChanged));

    public static bool GetHold(DependencyObject d) => (bool)d.GetValue(HoldProperty);
    public static void SetHold(DependencyObject d, bool value) => d.SetValue(HoldProperty, value);

    private static void OnHoldChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true) return; // what's already loaded stays
        if (d is Image image ? image.Source == null && GetUrl(d) is { Length: > 0 }
            : d is Border { Background: null } && GetBackgroundUrl(d) is { Length: > 0 }) Load(d);
    }

    public static int GetWidth(DependencyObject d) => (int)d.GetValue(WidthProperty);
    public static void SetWidth(DependencyObject d, int value) => d.SetValue(WidthProperty, value);

    /// <summary>Drops every decoded image (called when the window closes). The files on disk stay.</summary>
    public static void ClearCache()
    {
        Cache.Clear();
        Recent.Clear();
        _cacheBytes = 0;
    }

    /// <summary>
    /// Lets go of every picture under <paramref name="root"/> (it's out of sight for a while, and they come
    /// back from disk); <see cref="Restore"/> brings them back.
    /// </summary>
    public static void Release(DependencyObject root)
    {
        ForEach(root, d => Apply(d, null, fade: false));
        ClearCache();
    }

    public static void Restore(DependencyObject root) => ForEach(root, Load);

    private static void ForEach(DependencyObject d, Action<DependencyObject> act)
    {
        if (d is Image ? GetUrl(d) is { Length: > 0 } : GetBackgroundUrl(d) is { Length: > 0 }) act(d);
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++) ForEach(VisualTreeHelper.GetChild(d, i), act);
    }

    private static bool TryGet(string key, out ImageSource image)
    {
        if (Cache.TryGetValue(key, out var hit))
        {
            Recent.Remove(hit.Node);
            Recent.AddFirst(hit.Node);
            image = hit.Image;
            return true;
        }
        image = null!;
        return false;
    }

    private static void Put(string key, ImageSource image)
    {
        if (Cache.ContainsKey(key)) return;
        var bytes = image is BitmapSource b ? (long)b.PixelWidth * b.PixelHeight * 4 : 64 * 1024;
        Cache[key] = (image, Recent.AddFirst(key), bytes);
        _cacheBytes += bytes;
        while (_cacheBytes > CacheBytes && Recent.Last is { } oldest)
        {
            _cacheBytes -= Cache[oldest.Value].Bytes;
            Cache.Remove(oldest.Value);
            Recent.RemoveLast();
        }
    }

    /// <summary>
    /// The <c>Width</c> given in XAML is for a 2× screen (twice the size shown). Decoding at the screen's
    /// real scale instead means a quarter of the memory on a 100% display, with no visible difference.
    /// </summary>
    private static int DecodeWidth(DependencyObject d, int width)
    {
        var scale = d is Visual v ? VisualTreeHelper.GetDpi(v).DpiScaleX : 1.0;
        return Math.Max(16, (int)Math.Ceiling(width / 2.0 * Math.Clamp(scale, 1, 2)));
    }

    private static void OnSourceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) => Load(d);

    private static async void Load(DependencyObject d)
    {
        var url = d is Image ? GetUrl(d) : GetBackgroundUrl(d);
        var width = GetWidth(d);
        var decode = DecodeWidth(d, width);
        DynamicTint.Follow(d, url);
        if (string.IsNullOrEmpty(url) || GetHold(d))
        {
            Apply(d, null, fade: false);
            return;
        }

        var key = $"{decode}|{url}";
        if (TryGet(key, out var hit))
        {
            Apply(d, hit, fade: false);
            return;
        }

        var swap = GetSwapInPlace(d);
        if (!swap) Apply(d, null, fade: false); // don't show the previous cover while a recycled row loads the new one
        if (!Loading.TryGetValue(key, out var task))
        {
            task = LoadAsync(url, decode);
            Loading[key] = task;
        }
        var image = await task;
        // A page's covers tend to arrive together. Finishing on the dispatcher's normal priority would put
        // all of them ahead of the next frame (normal outranks rendering), which shows as a hitch; at
        // background priority frames keep being drawn in between, so covers stream in smoothly.
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
        Loading.Remove(key);
        if (image != null) Put(key, image);
        // Still wanted? (rows get recycled while scrolling)
        var now = d is Image ? GetUrl(d) : GetBackgroundUrl(d);
        if (now == url && GetWidth(d) == width && (image != null || !swap)) Apply(d, image, fade: !swap);
    }

    /// <param name="fade">Ease a cover in when it arrives late, instead of popping.</param>
    private static void Apply(DependencyObject d, ImageSource? image, bool fade)
    {
        fade &= image != null;
        switch (d)
        {
            case Image img:
                img.Source = image;
                img.BeginAnimation(UIElement.OpacityProperty, fade ? new DoubleAnimation(0, 1, FadeIn) : null);
                break;
            case Border border:
                if (image == null)
                {
                    border.Background = null;
                    break;
                }
                var brush = new ImageBrush(image) { Stretch = Stretch.UniformToFill };
                border.Background = brush;
                if (fade) brush.BeginAnimation(Brush.OpacityProperty, new DoubleAnimation(0, 1, FadeIn));
                break;
        }
    }

    private static async Task<ImageSource?> LoadAsync(string url, int width)
    {
        try
        {
            return await Task.Run(async () =>
            {
                using var busy = Yesify.Services.Log.Busy("covers");
                await using var file = await OpenAsync(url);
                return (ImageSource)Decode(file, width);
            });
        }
        catch (Exception e)
        {
            // By host, so one cover server having trouble shows as one line (repeats are counted).
            var host = Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme.StartsWith("http") ? u.Host : "local file";
            Yesify.Services.Log.Warn("covers", $"{host}: {Yesify.Services.Log.Describe(e)}");
            return null;
        }
    }

    /// <summary>
    /// The picture at <paramref name="width"/>, holding nothing but its own pixels. (A BitmapImage keeps the
    /// file it was read from in memory for as long as the picture is shown: often more than the picture.)
    /// </summary>
    internal static unsafe BitmapSource Decode(Stream file, int width)
    {
        var img = new BitmapImage();
        img.BeginInit();
        img.StreamSource = file;
        img.DecodePixelWidth = width;
        img.CacheOption = BitmapCacheOption.None; // decoded once, straight into the pixels below
        img.EndInit();

        int w = img.PixelWidth, h = img.PixelHeight;
        var stride = (w * img.Format.BitsPerPixel + 31) / 32 * 4;
        var size = stride * h;
        var pixels = System.Runtime.InteropServices.NativeMemory.Alloc((nuint)size);
        try
        {
            img.CopyPixels(new Int32Rect(0, 0, w, h), (nint)pixels, size, stride);
            var picture = BitmapSource.Create(w, h, img.DpiX, img.DpiY, img.Format, img.Palette, (nint)pixels, size, stride);
            picture.Freeze(); // usable from the UI thread
            return picture;
        }
        finally { System.Runtime.InteropServices.NativeMemory.Free(pixels); }
    }

    /// <summary>A picture's file, opened rather than read into memory where it's on disk.</summary>
    private static async Task<Stream> OpenAsync(string url)
    {
        static Stream Open(string path) => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 32 * 1024, FileOptions.SequentialScan);

        if (MixCovers.IsOwn(url)) return Open(await MixCovers.FileAsync(url)); // drawn by Yesify
        if (!url.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return Open(url);
        try
        {
            var file = DiskFile(url);
            if (File.Exists(file))
            {
                var saved = Open(file);
                if (saved.Length > 0) return saved;
                saved.Dispose();
            }
        }
        catch { /* unreadable: download it again */ }
        return new MemoryStream(await DownloadAsync(url));
    }

    private static string DiskFile(string url) => Path.Combine(DiskDir, Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(url))) + ".img");

    /// <summary>A picture's bytes, from the web (see <see cref="DownloadAsync"/>) or a local file.</summary>
    internal static Task<byte[]> BytesAsync(string url) =>
        url.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? DownloadAsync(url)
        : MixCovers.IsOwn(url) ? OwnBytesAsync(url) // drawn by Yesify
        : File.ReadAllBytesAsync(url);

    private static async Task<byte[]> OwnBytesAsync(string url) => await File.ReadAllBytesAsync(await MixCovers.FileAsync(url));

    /// <summary>The image's bytes: from disk if it was downloaded before, otherwise from the web (and saved).</summary>
    private static async Task<byte[]> DownloadAsync(string url)
    {
        var file = DiskFile(url);
        try
        {
            if (File.Exists(file))
            {
                var saved = await File.ReadAllBytesAsync(file);
                if (saved.Length > 0) return saved;
            }
        }
        catch { /* unreadable: download it again */ }

        var bytes = await Http.GetByteArrayAsync(url);
        try
        {
            PrepareDisk();
            var tmp = $"{file}.{Environment.CurrentManagedThreadId}.tmp";
            await File.WriteAllBytesAsync(tmp, bytes);
            File.Move(tmp, file, overwrite: true);
        }
        catch { /* the cache is a convenience */ }
        return bytes;
    }

    /// <summary>Once per run, before the first save: make the folder and delete the oldest covers if it has grown too big.</summary>
    private static void PrepareDisk()
    {
        if (_diskReady) return;
        lock (Loading)
        {
            if (_diskReady) return;
            _diskReady = true;
        }
        Directory.CreateDirectory(DiskDir);
        try
        {
            var files = new DirectoryInfo(DiskDir).GetFiles();
            var total = files.Sum(f => f.Length);
            if (total <= DiskLimitBytes) return;
            foreach (var f in files.OrderBy(f => f.LastWriteTimeUtc))
            {
                if (total <= DiskTargetBytes) break;
                try
                {
                    total -= f.Length;
                    f.Delete();
                }
                catch { /* in use */ }
            }
        }
        catch { /* trimming is best effort */ }
    }
}
