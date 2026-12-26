using System.Text;
using Checkme.BL.Domain;
using Checkme.Tests;

namespace Checkme.BL.Tests;

/// <summary>CM-103: a picture is told by its content.</summary>
public sealed class PictureContentTests
{
    [Fact]
    public void Jpeg_and_every_form_of_webp_are_told_apart()
    {
        Assert.Equal(PictureType.Jpeg, PictureContent.Detect(SamplePictures.Jpeg));
        Assert.Equal(PictureType.WebP, PictureContent.Detect(SamplePictures.WebPLossy));
        Assert.Equal(PictureType.WebP, PictureContent.Detect(SamplePictures.WebPLossless));
        Assert.Equal(PictureType.WebP, PictureContent.Detect(SamplePictures.WebPExtended));
    }

    public static TheoryData<string, byte[]> NoPictures()
    {
        var html = "<!doctype html><html><script>alert(1)</script></html>"u8.ToArray();
        byte[] riffOfHtmlsLength = [(byte)(html.Length + 4), 0, 0, 0];
        var noFrame = SamplePictures.Jpeg;
        noFrame[noFrame.AsSpan().IndexOf((ReadOnlySpan<byte>)[0xFF, 0xC2]) + 1] = 0xE1;
        var noWidth = SamplePictures.Jpeg;
        noWidth.AsSpan(noWidth.AsSpan().IndexOf((ReadOnlySpan<byte>)[0xFF, 0xC2]) + 7, 2).Clear();
        return new TheoryData<string, byte[]>
        {
            { "nothing", [] },
            { "HTML", html },
            { "HTML after the first bytes of a JPEG", [0xFF, 0xD8, 0xFF, .. html] },
            { "HTML after the header of a JPEG", [.. SamplePictures.Jpeg[..20], .. html] },
            { "HTML in the frame of a WebP", [.. "RIFF"u8, .. riffOfHtmlsLength, .. "WEBP"u8, .. html] },
            { "PNG", [0x89, .. "PNG\r\n"u8, 0x1A, 0x0A, 0, 0, 0, 13, .. "IHDR"u8, 0, 0, 0, 1, 0, 0, 0, 1] },
            { "GIF", [.. "GIF89a"u8, 1, 0, 1, 0, 0, 0, 0] },
            { "SVG", Encoding.UTF8.GetBytes("<svg xmlns='http://www.w3.org/2000/svg'/>") },
            { "WAV, a RIFF file too", [.. "RIFF"u8, 20, 0, 0, 0, .. "WAVEfmt "u8, .. new byte[12]] },
            { "a JPEG without a frame header", noFrame },
            { "a JPEG without a width", noWidth },
            { "a WebP that was cut off", SamplePictures.WebPLossy[..^4] },
            { "a WebP with something after it", [.. SamplePictures.WebPLossy, .. html] },
        };
    }

    [Theory]
    [MemberData(nameof(NoPictures))]
    public void Anything_else_is_no_picture(string what, byte[] content) =>
        Assert.True(PictureContent.Detect(content) is null, what);

    [Fact]
    public void A_jpeg_cut_off_before_its_image_data_is_no_picture_and_no_length_breaks_the_check()
    {
        var jpeg = SamplePictures.Jpeg;
        var scan = jpeg.AsSpan().IndexOf((ReadOnlySpan<byte>)[0xFF, 0xDA]);
        for (var length = 0; length <= scan + 4; length++)
        {
            Assert.Null(PictureContent.Detect(jpeg.AsSpan(0, length)));
        }

        for (var length = 0; length < SamplePictures.WebPExtended.Length; length++)
        {
            Assert.Null(PictureContent.Detect(SamplePictures.WebPExtended.AsSpan(0, length)));
        }
    }
}
