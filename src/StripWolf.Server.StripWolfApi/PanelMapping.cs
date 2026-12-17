using StripWolf.Formats.Panels;
using StripWolf.Server.Contracts.StripWolf;
using StripWolf.Server.Domain.Panels;

namespace StripWolf.Server.StripWolfApi;

/// <summary>The panels of book pages as the API's contracts (docs/panels.md)</summary>
public static class PanelMapping
{
    public static BookPanelsDto ToDto(this IReadOnlyList<PagePanels> pages, string bookId) =>
        new(bookId, pages.Select(page => new PagePanelsDto(page.Number, page.Source, page.Reviewed, page.Panels.Select(ToDto).ToList())).ToList());

    public static PagePanelsDto ToDto(this PagePanels page) =>
        new(page.Number, page.Source, page.Reviewed, page.Panels.Select(ToDto).ToList());

    public static string ToDto(this StripWolf.Server.Application.Panels.PanelFileState state) => state switch
    {
        StripWolf.Server.Application.Panels.PanelFileState.Writable => PanelFileStates.Writable,
        StripWolf.Server.Application.Panels.PanelFileState.Format => PanelFileStates.Format,
        StripWolf.Server.Application.Panels.PanelFileState.ReadOnly => PanelFileStates.ReadOnly,
        StripWolf.Server.Application.Panels.PanelFileState.Missing => PanelFileStates.Missing,
        StripWolf.Server.Application.Panels.PanelFileState.Converted => PanelFileStates.Converted,
        StripWolf.Server.Application.Panels.PanelFileState.Convert => PanelFileStates.Convert,
        StripWolf.Server.Application.Panels.PanelFileState.Converting => PanelFileStates.Converting,
        _ => PanelFileStates.NothingReviewed,
    };

    public static Panel ToDomain(this PanelDto panel) =>
        new(panel.X, panel.Y, panel.Width, panel.Height, panel.Points?.Select(point => new PanelPoint(point.X, point.Y)).ToList());

    public static PanelDto ToDto(Panel panel) =>
        new(panel.X, panel.Y, panel.Width, panel.Height, panel.Polygon?.Select(point => new PanelPointDto(point.X, point.Y)).ToList());
}
