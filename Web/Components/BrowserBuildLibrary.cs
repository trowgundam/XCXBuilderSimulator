using System.Text.Json;
using Microsoft.JSInterop;
using XCXBuilderSimulator.Shared;

namespace XCXBuilderSimulator.Web.Components;

internal sealed class BrowserBuildLibrary(IJSRuntime js, BuildPlanner planner)
{
    private const string DefaultId = "default";

    internal sealed record Entry(string Id, BuildDocument Document)
    {
        public bool SaveFailed { get; set; }
    }

    private readonly List<Entry> entries = [];
    private bool selectionFailed;
    public IReadOnlyList<Entry> Entries => entries;
    public Entry Current { get; private set; } = null!;
    public Entry? Deleted { get; private set; }
    public bool StorageError => Current.SaveFailed || selectionFailed;
    public bool HasUnreadableBuilds { get; private set; }

    public async Task LoadAsync(Func<BuildDocument> createStarter)
    {
        string? activeId = null;
        string starterId = DefaultId;
        try
        {
            var saved = await js.InvokeAsync<JsonElement>("xcx.loadBuildLibrary");
            activeId = saved.GetProperty("activeId").GetString();
            foreach (var item in saved.GetProperty("builds").EnumerateObject())
            {
                if (item.NameEquals(DefaultId)) starterId = NewId();
                try
                {
                    var document = BuildDocument.Import(item.Value.GetString()!);
                    planner.Repair(document);
                    entries.Add(new Entry(item.Name, document));
                }
                catch (Exception error) when (error is JsonException or InvalidDataException or ArgumentException)
                {
                    HasUnreadableBuilds = true;
                }
            }
        }
        catch (JSException)
        {
            Current = new Entry(NewId(), createStarter()) { SaveFailed = true };
            entries.Add(Current);
            return;
        }

        if (entries.Count == 0)
        {
            Current = new Entry(starterId, createStarter());
            entries.Add(Current);
            await SaveAsync();
            await RememberSelectionAsync();
            return;
        }

        Current = entries.Find(entry => entry.Id == activeId) ?? entries[0];
    }

    public Task AddAsync(BuildDocument document)
    {
        planner.Repair(document);
        return SaveNewAsync(document);
    }

    private async Task SaveNewAsync(BuildDocument document)
    {
        document.Name = AvailableName(document.Name);
        Current = new Entry(NewId(), document);
        entries.Add(Current);
        await SaveAsync();
        await RememberSelectionAsync();
    }

    public Task DuplicateAsync(string id) => entries.Find(entry => entry.Id == id) is { } source
        ? SaveNewAsync(BuildDocument.Import(source.Document.Export()))
        : Task.CompletedTask;

    public async Task DeleteAsync(string id, Func<BuildDocument> createStarter)
    {
        if (entries.Find(entry => entry.Id == id) is not { } removed) return;
        await js.InvokeVoidAsync("xcx.deleteBuild", removed.Id);
        int index = entries.IndexOf(removed);
        if (index < 0) return;
        entries.RemoveAt(index);
        Deleted = removed;
        if (!ReferenceEquals(removed, Current)) return;
        if (entries.Count == 0)
        {
            await AddAsync(createStarter());
            return;
        }
        await SelectAsync(entries[Math.Min(index, entries.Count - 1)].Id);
    }

    public async Task UndoDeleteAsync()
    {
        if (Deleted is not { } removed) return;
        var document = removed.Document;
        document.Name = AvailableName(document.Name);
        await js.InvokeVoidAsync("xcx.saveBuild", removed.Id, document.Export());
        if (!ReferenceEquals(Deleted, removed)) return;
        removed.SaveFailed = false;
        entries.Add(removed);
        Deleted = null;
        await SelectAsync(removed.Id);
    }

    public string ExportBackup() => "[" + string.Join(',', entries.Select(entry => entry.Document.Export())) + "]";

    public async Task ImportFileAsync(string json)
    {
        using var file = JsonDocument.Parse(json);
        if (file.RootElement.ValueKind != JsonValueKind.Array)
        {
            await AddAsync(BuildDocument.Import(json));
            return;
        }
        if (file.RootElement.GetArrayLength() == 0)
        {
            throw new InvalidDataException("The backup is empty.");
        }

        var names = entries.Select(entry => entry.Document.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var restored = new List<Entry>();
        foreach (var value in file.RootElement.EnumerateArray())
        {
            if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty("format", out _))
            {
                throw new InvalidDataException("A build in the backup is missing its format.");
            }
            var document = BuildDocument.Import(value.GetRawText());
            planner.Repair(document);
            document.Name = AvailableName(document.Name, names);
            names.Add(document.Name);
            restored.Add(new Entry(NewId(), document));
        }
        await js.InvokeVoidAsync("xcx.restoreBuilds", restored.Select(entry => entry.Id).ToArray(),
            restored.Select(entry => entry.Document.Export()).ToArray());
        entries.AddRange(restored);
        await SelectAsync(restored[0].Id);
    }

    public async Task SelectAsync(string id)
    {
        if (entries.Find(entry => entry.Id == id) is not { } entry || ReferenceEquals(entry, Current)) return;
        Current = entry;
        if (Current.SaveFailed) await SaveAsync();
        await RememberSelectionAsync();
    }

    public Task RenameAsync(string? name)
    {
        Current.Document.Name = AvailableName(string.IsNullOrWhiteSpace(name) ? "Cross" : name.Trim(), Current);
        return SaveAsync();
    }

    public async Task SaveAsync()
    {
        var entry = Current;
        bool retrySelection = StorageError;
        try
        {
            await js.InvokeVoidAsync("xcx.saveBuild", entry.Id, entry.Document.Export());
            entry.SaveFailed = false;
        }
        catch (JSException)
        {
            entry.SaveFailed = true;
        }
        if (retrySelection && ReferenceEquals(entry, Current)) await RememberSelectionAsync();
    }

    private async Task RememberSelectionAsync()
    {
        selectionFailed = false;
        if (Current.SaveFailed) return;
        try
        {
            await js.InvokeVoidAsync("xcx.selectBuild", Current.Id);
        }
        catch (JSException)
        {
            selectionFailed = true;
        }
    }

    private string AvailableName(string name, Entry? renamed = null) => AvailableName(name,
        entries.Where(entry => !ReferenceEquals(entry, renamed)).Select(entry => entry.Document.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase));

    private static string AvailableName(string name, HashSet<string> usedNames)
    {
        string candidate = name;
        for (int number = 2; usedNames.Contains(candidate); number++)
        {
            string suffix = $" ({number})";
            int length = Math.Min(name.Length, 60 - suffix.Length);
            if (char.IsHighSurrogate(name[length - 1])) length--;
            candidate = name[..length].TrimEnd() + suffix;
        }
        return candidate;
    }

    private static string NewId() => Guid.NewGuid().ToString("N");
}
