using System.Text;

namespace Koan.Media.Core.Tests.Specs.Svg;

/// <summary>
/// The rasterize target of an SVG obeys the output edge limit, whether the recipe names the size or the
/// document's own size is the only one there is.
/// </summary>
public sealed class SvgOutputEdgeSpec
{
    private static MemoryStream Svg(string viewBox) => new(Encoding.UTF8.GetBytes(
        $"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"{viewBox}\"><rect width=\"10\" height=\"10\" fill=\"red\"/></svg>"));

    [Fact]
    public async Task A_named_width_past_the_edge_limit_is_refused()
    {
        await using var src = Svg("0 0 10 10");
        Func<Task> render = async () => await src.AsMedia(limits: new MediaPipelineLimits { MaxOutputEdge = 100 })
            .Resize(500)
            .EncodeAs("png")
            .ToBytes();
        var ex = await render.Should().ThrowAsync<MediaSourceLimitException>();
        ex.Which.LimitName.Should().Be("maxOutputEdge");
    }

    [Fact]
    public async Task A_named_height_past_the_edge_limit_is_refused_through_the_derived_width()
    {
        await using var src = Svg("0 0 40 10");
        Func<Task> render = async () => await src.AsMedia(limits: new MediaPipelineLimits { MaxOutputEdge = 100 })
            .Resize(height: 50)
            .EncodeAs("png")
            .ToBytes();
        var ex = await render.Should().ThrowAsync<MediaSourceLimitException>();
        ex.Which.LimitName.Should().Be("maxOutputEdge");
    }

    [Fact]
    public async Task A_target_inside_the_edge_limit_renders()
    {
        await using var src = Svg("0 0 20 10");
        var output = await src.AsMedia(limits: new MediaPipelineLimits { MaxOutputEdge = 100 })
            .Resize(80)
            .EncodeAs("png")
            .ToBytes();
        output.Width.Should().Be(80);
        output.Height.Should().Be(40);
    }
}
