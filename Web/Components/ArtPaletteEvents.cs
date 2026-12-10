using Microsoft.AspNetCore.Components;

namespace XCXBuilderSimulator.Web.Components;

[EventHandler("onartpalettemove", typeof(ArtPaletteMoveEventArgs))]
public static class EventHandlers { }

public sealed class ArtPaletteMoveEventArgs : EventArgs
{
    public int From { get; set; }
    public int To { get; set; }
    public string? ArtId { get; set; }
}
