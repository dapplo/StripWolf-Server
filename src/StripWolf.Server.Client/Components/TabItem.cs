namespace StripWolf.Server.Client.Components;

/// <summary>A tab of a <see cref="TabBar"/></summary>
/// <param name="Key">What <see cref="TabBar.Active"/> and <see cref="TabBar.OnSelect"/> name it by</param>
/// <param name="Label">Its text</param>
/// <param name="Count">A number after the text; 0 shows none</param>
/// <param name="CountTitle">What the number counts (tooltip and screen readers)</param>
/// <param name="Mark">Not null: a dot after the text, with this tooltip</param>
public sealed record TabItem(string Key, string Label, int Count = 0, string? CountTitle = null, string? Mark = null);
