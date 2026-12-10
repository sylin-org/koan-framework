using System.Text;

namespace Koan.Media.Core.Tests.Specs.Svg;

/// <summary>
/// An SVG is rasterized at the size the recipe names, never at an intrinsic size it declares. A recipe that
/// names one edge gets the other from the aspect ratio, so the output limit sees both before Skia allocates.
/// </summary>
public sealed class SvgIntrinsicSizeSpec
{
    private static MemoryStream Svg(string viewBox) => new(Encoding.UTF8.GetBytes(
        $"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"{viewBox}\"><rect width=\"10\" height=\"10\" fill=\"red\"/></svg>"));

    [Fact]
    public async Task A_width_alone_is_refused_when_the_derived_height_passes_the_output_limit()
    {
        await using var src = Svg("0 0 10 10");
        Func<Task> render = async () => await src.AsMedia(limits: new MediaPipelineLimits { MaxOutputMegapixels = 1 })
            .Resize(20000)
            .EncodeAs("png")
            .ToBytes();
        var ex = await render.Should().ThrowAsync<MediaSourceLimitException>();
        ex.Which.LimitName.Should().Be("maxOutputMegapixels");
    }

    [Fact]
    public async Task A_height_alone_is_refused_when_the_derived_width_passes_the_output_limit()
    {
        await using var src = Svg("0 0 10 10");
        Func<Task> render = async () => await src.AsMedia(limits: new MediaPipelineLimits { MaxOutputMegapixels = 1 })
            .Resize(height: 20000)
            .EncodeAs("png")
            .ToBytes();
        var ex = await render.Should().ThrowAsync<MediaSourceLimitException>();
        ex.Which.LimitName.Should().Be("maxOutputMegapixels");
    }

    [Fact]
    public async Task A_width_alone_rasterizes_at_the_aspect_ratio()
    {
        await using var src = Svg("0 0 20 10");
        var output = await src.AsMedia(limits: MediaPipelineLimits.Defaults)
            .Resize(200)
            .EncodeAs("png")
            .ToBytes();
        output.Width.Should().Be(200);
        output.Height.Should().Be(100);
    }
}
