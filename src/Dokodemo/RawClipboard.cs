using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;

namespace Dokodemo;

/// <summary>クリップボードの1つの形式。登録形式は名前で、標準形式は番号でやり取りする (番号はPCごとに違うため)。</summary>
public sealed record ClipFormat(uint Id, string? Name, byte[] Data);

/// <summary>
/// クリップボードの中身を形式ごとまるごと読み書きする。
/// Excel のセルなら Biff12 / XML Spreadsheet / HTML / RTF / テキストなどがそのまま渡るので、
/// 相手PCの Excel でも同じPC内でコピペしたのと同じように (書式・数式つきで) 貼り付けられる。
///
/// 画像は DIB のままだと大きい (4K のスクショで約 33MB) ため、PNG に変換して送り、
/// 受け取った側で DIB と PNG の両方に戻す。
/// </summary>
internal static class RawClipboard
{
    /// <summary>画像を PNG にして運ぶための、Dokodemo だけが使う形式名。</summary>
    public const string ImagePngName = "Dokodemo/ImagePng";

    const uint CF_TEXT = 1, CF_BITMAP = 2, CF_METAFILEPICT = 3, CF_TIFF = 6, CF_OEMTEXT = 7, CF_DIB = 8,
        CF_PALETTE = 9, CF_UNICODETEXT = 13, CF_ENHMETAFILE = 14, CF_HDROP = 15, CF_DIBV5 = 17;

    /// <summary>このPCでしか意味を持たない形式 (OLE のオブジェクト、リンク、ファイルの場所など)。</summary>
    static readonly HashSet<string> LocalOnlyNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Embed Source", "Embedded Object", "Object Descriptor", "Link Source", "Link Source Descriptor",
        "ObjectLink", "OwnerLink", "Link", "Native", "Ole Private Data", "DataObject",
        "FileName", "FileNameW", "Shell IDList Array", "Preferred DropEffect", "Shell Object Offsets",
        "FileGroupDescriptor", "FileGroupDescriptorW", "FileContents", "DragContext", "DragImageBits",
        "UniformResourceLocator", "UniformResourceLocatorW", "WindowsForms10PersistentObject",
    };

    static readonly HashSet<string> SpreadsheetNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Biff12", "Biff8", "Biff5", "XML Spreadsheet",
    };

    static readonly HashSet<string> ImageNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "PNG", "image/png", "JFIF", "image/jpeg", "GIF", "image/gif", "image/bmp",
    };

    static bool IsImage(uint id, string? name) =>
        id is CF_BITMAP or CF_DIB or CF_DIBV5 or CF_TIFF or CF_ENHMETAFILE or CF_METAFILEPICT
        || (name != null && (ImageNames.Contains(name) || name.StartsWith("System.Drawing.", StringComparison.Ordinal)));

    /// <summary>メモリの塊 (HGLOBAL) ではない標準形式。中身をそのまま運べない。</summary>
    static bool IsHandleFormat(uint id) =>
        id is CF_BITMAP or CF_METAFILEPICT or CF_PALETTE or CF_ENHMETAFILE
        || id is >= 0x80 and <= 0x8F       // CF_OWNERDISPLAY, CF_DSP*
        || id is >= 0x200 and <= 0x3FF;    // CF_PRIVATEFIRST〜CF_GDIOBJLAST

    /// <summary>今のクリップボードの中身を読む。何も運べるものがなければ null。</summary>
    public static List<ClipFormat>? Read(nint hwnd, bool text, bool image, long maxBytes)
    {
        var formats = new List<ClipFormat>();
        int imageIndex = -1;
        long total = 0;

        Open(hwnd);
        try
        {
            var ids = new List<(uint id, string? name)>();
            for (uint f = Native.EnumClipboardFormats(0); f != 0; f = Native.EnumClipboardFormats(f))
                ids.Add((f, f >= 0xC000 ? FormatName(f) : null));

            bool spreadsheet = ids.Any(x => x.name != null && SpreadsheetNames.Contains(x.name));
            bool hasUnicode = ids.Any(x => x.id == CF_UNICODETEXT);

            foreach (var (id, name) in ids)
            {
                if (IsImage(id, name))
                {
                    // 表のコピーに付いてくる画像 (範囲を絵にしたもの) は送らない。重いうえに、
                    // 相手側で「画像として貼られる」原因になる
                    if (!spreadsheet && imageIndex < 0)
                        imageIndex = formats.Count;
                    continue;
                }
                if (!text || id == CF_HDROP || IsHandleFormat(id) || (name != null && LocalOnlyNames.Contains(name)))
                    continue;
                // ANSI 版のテキストは Unicode 版から相手の Windows が作るので送らない
                if (hasUnicode && id is CF_TEXT or CF_OEMTEXT)
                    continue;

                var data = ReadData(id);
                if (data == null)
                    continue;
                total += data.Length;
                if (total > maxBytes)
                    throw new ClipCodec.TooLarge(total);
                formats.Add(new ClipFormat(name != null ? 0 : id, name, data));
            }
        }
        finally
        {
            Native.CloseClipboard();
        }

        if (image && imageIndex >= 0 && ReadImageAsPng() is byte[] png)
            formats.Insert(Math.Min(imageIndex, formats.Count), new ClipFormat(0, ImagePngName, png));

        return formats.Count > 0 ? formats : null;
    }

    /// <summary>受け取った形式をまとめてクリップボードに書き込む。</summary>
    public static void Write(nint hwnd, IReadOnlyList<ClipFormat> formats)
    {
        var items = new List<(uint id, byte[] data)>();
        foreach (var f in formats)
        {
            if (f.Name == ImagePngName)
            {
                items.Add((CF_DIB, PngToDib(f.Data)));
                items.Add((Native.RegisterClipboardFormat("PNG"), f.Data));
                continue;
            }
            uint id = f.Name != null ? Native.RegisterClipboardFormat(f.Name) : f.Id;
            if (id != 0)
                items.Add((id, f.Data));
        }

        Open(hwnd);
        try
        {
            Native.EmptyClipboard();
            foreach (var (id, data) in items)
            {
                var h = Native.GlobalAlloc(Native.GMEM_MOVEABLE, (nuint)Math.Max(1, data.Length));
                if (h == 0)
                    continue;
                var ptr = Native.GlobalLock(h);
                if (ptr == 0)
                {
                    Native.GlobalFree(h);
                    continue;
                }
                Marshal.Copy(data, 0, ptr, data.Length);
                Native.GlobalUnlock(h);
                // 成功したらメモリの持ち主はクリップボードになる
                if (Native.SetClipboardData(id, h) == 0)
                    Native.GlobalFree(h);
            }
        }
        finally
        {
            Native.CloseClipboard();
        }
    }

    static void Open(nint hwnd)
    {
        for (int attempt = 0; attempt < 20; attempt++)
        {
            if (Native.OpenClipboard(hwnd))
                return;
            Thread.Sleep(25);
        }
        throw new ExternalException("クリップボードがほかのアプリに使われています");
    }

    static string? FormatName(uint id)
    {
        var sb = new StringBuilder(256);
        return Native.GetClipboardFormatName(id, sb, sb.Capacity) > 0 ? sb.ToString() : null;
    }

    static byte[]? ReadData(uint id)
    {
        var h = Native.GetClipboardData(id);
        if (h == 0)
            return null;
        var size = Native.GlobalSize(h);
        if (size == 0 || size > int.MaxValue)
            return null;
        var ptr = Native.GlobalLock(h);
        if (ptr == 0)
            return null;
        try
        {
            var data = new byte[(int)size];
            Marshal.Copy(ptr, data, 0, data.Length);
            return data;
        }
        finally
        {
            Native.GlobalUnlock(h);
        }
    }

    static byte[]? ReadImageAsPng()
    {
        try
        {
            // 透過を保つため、PNG 形式があればそれをそのまま使う
            if (Clipboard.GetData("PNG") is MemoryStream png)
                return png.ToArray();
            using var image = Clipboard.GetImage();
            if (image == null)
                return null;
            using var ms = new MemoryStream();
            image.Save(ms, ImageFormat.Png);
            return ms.ToArray();
        }
        catch (ExternalException)
        {
            return null;
        }
    }

    /// <summary>PNG を CF_DIB (BITMAPINFOHEADER + 32bit のボトムアップ画素) にする。</summary>
    public static byte[] PngToDib(byte[] png)
    {
        using var ms = new MemoryStream(png);
        using var src = new Bitmap(ms);
        using var bmp = src.Clone(new Rectangle(0, 0, src.Width, src.Height), PixelFormat.Format32bppArgb);
        int w = bmp.Width, h = bmp.Height, stride = w * 4;
        var dib = new byte[40 + stride * h];
        BitConverter.TryWriteBytes(dib.AsSpan(0), 40);       // biSize
        BitConverter.TryWriteBytes(dib.AsSpan(4), w);        // biWidth
        BitConverter.TryWriteBytes(dib.AsSpan(8), h);        // biHeight (正 = ボトムアップ)
        BitConverter.TryWriteBytes(dib.AsSpan(12), (short)1);  // biPlanes
        BitConverter.TryWriteBytes(dib.AsSpan(14), (short)32); // biBitCount
        BitConverter.TryWriteBytes(dib.AsSpan(20), stride * h); // biSizeImage (biCompression = BI_RGB = 0)

        var bits = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            for (int y = 0; y < h; y++)
                Marshal.Copy(bits.Scan0 + y * bits.Stride, dib, 40 + (h - 1 - y) * stride, stride);
        }
        finally
        {
            bmp.UnlockBits(bits);
        }
        return dib;
    }
}
