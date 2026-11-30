using System;

namespace DeskCraft.Models;

public sealed record DockEntry
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string Name { get; init; } = "";
    public string Target { get; init; } = "";
    public string AppId { get; init; } = "";
    public string Group { get; init; } = "默认";
    public string DisplayName => $"{Name}  ·  {Group}";
}
