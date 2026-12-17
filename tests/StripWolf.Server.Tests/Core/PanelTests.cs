using StripWolf.Formats.Panels;
using StripWolf.Formats.Metadata;
using StripWolf.Server.Domain.Panels;

namespace StripWolf.Server.Tests.Core;

/// <summary>Panels of pages (docs/panels.md): ACBF frames normalized to the page, and the stored text form</summary>
public class PanelTests
{
    private static AcbfFrame Frame(params (double X, double Y)[] points) => new([.. points.Select(point => new AcbfPoint(point.X, point.Y))]);

    [Fact]
    public void Acbf_frames_become_normalized_panels_in_their_order()
    {
        var panels = AcbfPanels.FromFrames(
        [
            Frame((0, 0), (100, 0), (100, 50), (0, 50)),
            Frame((100, 50), (200, 60), (190, 100), (110, 100)),
        ], 200, 100);

        Assert.Equal(2, panels.Count);
        Assert.Equal(new Panel(0, 0, 0.5, 0.5), panels[0]);
        Assert.Null(panels[0].Polygon);
        Assert.Equal(0.5, panels[1].X, 6);
        Assert.Equal(0.5, panels[1].Y, 6);
        Assert.Equal(0.5, panels[1].Width, 6);
        Assert.Equal(0.5, panels[1].Height, 6);
        Assert.Equal(4, panels[1].Polygon!.Count);
        Assert.Equal(new PanelPoint(0.95, 1), panels[1].Polygon![2]);
    }

    [Fact]
    public void Frames_are_clamped_to_the_page_and_tiny_or_broken_ones_dropped()
    {
        var panels = AcbfPanels.FromFrames(
        [
            Frame((-20, -10), (250, -10), (250, 120), (-20, 120)),
            Frame((10, 10), (11, 10), (11, 11), (10, 11)),
            Frame((10, 10)),
            Frame((double.NaN, 5), (double.PositiveInfinity, 5)),
        ], 200, 100);
        Assert.Equal([new Panel(0, 0, 1, 1)], panels);
    }

    [Fact]
    public void Without_a_page_size_there_are_no_panels()
    {
        Assert.Empty(AcbfPanels.FromFrames([Frame((0, 0), (10, 0), (10, 10), (0, 10))], null, 100));
        Assert.Empty(AcbfPanels.FromFrames([Frame((0, 0), (10, 0), (10, 10), (0, 10))], 100, 0));
    }

    [Fact]
    public void At_most_a_bounded_number_of_panels_per_page()
    {
        var frames = Enumerable.Range(0, 500).Select(_ => Frame((0, 0), (10, 0), (10, 10), (0, 10))).ToList();
        Assert.Equal(AcbfPanels.MaxPanelsPerPage, AcbfPanels.FromFrames(frames, 100, 100).Count);
    }

    [Fact]
    public void The_codec_round_trips_rectangles_and_polygons()
    {
        IReadOnlyList<Panel> panels =
        [
            new Panel(0, 0, 0.5, 0.25),
            new Panel(0.1234, 0.5, 0.75, 0.5, [new(0.1234, 0.5), new(0.8734, 0.5), new(0.5, 1)]),
        ];
        var text = PanelCodec.Encode(panels);
        Assert.Equal("0,0,0.5,0.25;0.1234,0.5,0.75,0.5|0.1234 0.5 0.8734 0.5 0.5 1", text);
        var decoded = PanelCodec.Decode(text);
        Assert.Equal(panels[0], decoded[0]);
        Assert.Equal(panels[1].Polygon, decoded[1].Polygon);
    }

    [Fact]
    public void The_codec_rounds_and_skips_malformed_parts()
    {
        Assert.Equal("0.3333,0,1,1", PanelCodec.Encode([new Panel(1 / 3d, 0, 1, 1)]));
        var decoded = PanelCodec.Decode("0,0,1,1;garbage;0,0,2,1;0.1,0.1,0.2,0.2|0.1 0.1 0.2;;0.5,0.5,0.5,0.5|x y");
        Assert.Equal([new Panel(0, 0, 1, 1), new Panel(0.1, 0.1, 0.2, 0.2), new Panel(0.5, 0.5, 0.5, 0.5)], decoded);
        Assert.Empty(PanelCodec.Decode(null));
        Assert.Empty(PanelCodec.Decode(""));
    }

    [Fact]
    public void A_persons_panels_outrank_acbf_and_acbf_outranks_a_detection()
    {
        Assert.True(PanelSources.Rank(PanelSources.Edited) > PanelSources.Rank(PanelSources.Acbf));
        Assert.True(PanelSources.Rank(PanelSources.Acbf) > PanelSources.Rank(PanelSources.Detected));
        Assert.Equal(0, PanelSources.Rank("SOMETHING"));
    }
}

public class PanelEditTests
{
    [Fact]
    public void Edited_panels_are_clamped_and_kept_in_order()
    {
        var (panels, error) = PanelEdits.Clean(
        [
            new Panel(0.5, 0, 0.6, 0.5),
            new Panel(-0.005, 0.5, 1, 0.5, [new(0, 0.5), new(1.005, 0.6), new(1, 1)]),
            new Panel(0, 0, 0.5, 0.5, [new(0, 0), new(1, 1)]),
        ]);
        Assert.Null(error);
        Assert.Equal(new Panel(0.5, 0, 0.5, 0.5), panels![0]);
        Assert.Equal(0, panels[1].X);
        Assert.Equal(new PanelPoint(1, 0.6), panels[1].Polygon![1]);
        Assert.Null(panels[2].Polygon);
        Assert.Empty(PanelEdits.Clean(null).Panels!);
    }

    [Fact]
    public void An_outline_as_detailed_as_a_file_frame_can_be_saved_back()
    {
        var points = Enumerable.Range(0, AcbfFrames.MaxPointsPerFrame).Select(i => new PanelPoint(i / 2000.0, i % 2 == 0 ? 0 : 1)).ToList();
        var (panels, error) = PanelEdits.Clean([new Panel(0, 0, 0.5, 1, points)]);
        Assert.Null(error);
        Assert.Equal(AcbfFrames.MaxPointsPerFrame, Assert.Single(panels!).Polygon!.Count);
    }

    [Fact]
    public void Broken_panels_are_refused()
    {
        Assert.NotNull(PanelEdits.Clean([new Panel(0, 0, 0.005, 0.5)]).Error);
        Assert.NotNull(PanelEdits.Clean([new Panel(double.NaN, 0, 0.5, 0.5)]).Error);
        Assert.NotNull(PanelEdits.Clean([new Panel(0, 1.2, 0.5, 0.5)]).Error);
        Assert.NotNull(PanelEdits.Clean([null!]).Error);
        Assert.NotNull(PanelEdits.Clean([.. Enumerable.Range(0, 201).Select(_ => new Panel(0, 0, 1, 1))]).Error);
        Assert.NotNull(PanelEdits.Clean([new Panel(0, 0, 1, 1, [.. Enumerable.Range(0, PanelEdits.MaxPoints + 1).Select(_ => new PanelPoint(0, 0))])]).Error);
    }
}
