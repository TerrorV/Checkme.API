namespace Checkme.Tests;

/// <summary>Real pictures of 4 x 3 pixels, as Pillow writes them. Also compiled into Checkme.API.Tests.</summary>
internal static class SamplePictures
{
    public static byte[] Jpeg => Convert.FromBase64String(
        "/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDACgcHiMeGSgjISMtKygwPGRBPDc3PHtYXUlkkYCZlo+AjIqgtObDoKrarYqMyP/L2u71////m8H////6/+b9//j/2wBDASst"
        + "LTw1PHZBQXb4pYyl+Pj4+Pj4+Pj4+Pj4+Pj4+Pj4+Pj4+Pj4+Pj4+Pj4+Pj4+Pj4+Pj4+Pj4+Pj4+Pj4+Pj/wgARCAADAAQDASIAAhEBAxEB/8QAFQABAQAAAAAAAAAA"
        + "AAAAAAAAAAP/xAAVAQEBAAAAAAAAAAAAAAAAAAACBP/aAAwDAQACEAMQAAABkDR//8QAFBABAAAAAAAAAAAAAAAAAAAAAP/aAAgBAQABBQJ//8QAFBEBAAAAAAAAAAAA"
        + "AAAAAAAAAP/aAAgBAwEBPwF//8QAFBEBAAAAAAAAAAAAAAAAAAAAAP/aAAgBAgEBPwF//8QAFBABAAAAAAAAAAAAAAAAAAAAAP/aAAgBAQAGPwJ//8QAFBABAAAAAAAA"
        + "AAAAAAAAAAAAAP/aAAgBAQABPyF//9oADAMBAAIAAwAAABDz/8QAFBEBAAAAAAAAAAAAAAAAAAAAAP/aAAgBAwEBPxB//8QAFBEBAAAAAAAAAAAAAAAAAAAAAP/aAAgB"
        + "AgEBPxB//8QAFBABAAAAAAAAAAAAAAAAAAAAAP/aAAgBAQABPxB//9k=");

    public static byte[] WebPLossy => Convert.FromBase64String(
        "UklGRjQAAABXRUJQVlA4ICgAAABwAQCdASoEAAMABUB8JaACdAFAAAD+5s7MMJgnX/wQX8QX8QT7AAAA");

    public static byte[] WebPLossless => Convert.FromBase64String("UklGRh4AAABXRUJQVlA4TBEAAAAvA4AAAAdQjyIXpf+BiOh/AAA=");

    /// <summary>The extended form, here with EXIF data.</summary>
    public static byte[] WebPExtended => Convert.FromBase64String(
        "UklGRlwAAABXRUJQVlA4WAoAAAAIAAAAAwAAAgAAVlA4ICgAAABwAQCdASoEAAMABUB8JaACdAFAAAD+5s7MMJgnX/wQX8QX8QT7AAAARVhJRg4AAABJSSoACAAAAAAAAAAAAA==");

    /// <summary>A JPEG of any length; what follows the end marker is ignored by every reader.</summary>
    public static byte[] JpegOf(int length)
    {
        var content = Jpeg;
        Array.Resize(ref content, length);
        return content;
    }
}
