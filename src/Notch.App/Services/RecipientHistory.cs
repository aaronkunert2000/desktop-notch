using System.IO;
using System.Text.Json;

namespace Notch.Services;

/// <summary>Lokale Historie der über das Notch gesendeten Empfänger (Autofill ab dem ersten Zeichen).</summary>
public sealed class RecipientHistory
{
    private sealed class Entry
    {
        public string Address { get; set; } = "";
        public int Count { get; set; }
        public DateTime Last { get; set; }
    }

    private static readonly string FilePath = Path.Combine(Log.Dir, "recipients.json");
    private readonly List<Entry> _entries = Load();

    public IReadOnlyList<string> Suggest(string prefix, int max = 5)
    {
        prefix = prefix.Trim();
        if (prefix.Length == 0) return Array.Empty<string>();

        return _entries
            .Where(e => e.Address.Contains(prefix, StringComparison.OrdinalIgnoreCase)
                        && !e.Address.Equals(prefix, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(e => e.Address.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(e => e.Count)
            .ThenByDescending(e => e.Last)
            .Take(max)
            .Select(e => e.Address)
            .ToList();
    }

    public void Add(string address)
    {
        var entry = _entries.FirstOrDefault(e => e.Address.Equals(address, StringComparison.OrdinalIgnoreCase));
        if (entry is null) _entries.Add(entry = new Entry { Address = address });
        entry.Count++;
        entry.Last = DateTime.Now;
        Save();
    }

    private static List<Entry> Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<List<Entry>>(File.ReadAllText(FilePath)) ?? new List<Entry>();
        }
        catch (Exception ex)
        {
            Log.Error("Empfänger-Historie nicht lesbar", ex);
        }
        return new List<Entry>();
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Log.Dir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(_entries));
        }
        catch (Exception ex)
        {
            Log.Error("Empfänger-Historie nicht speicherbar", ex);
        }
    }
}
