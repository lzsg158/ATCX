using System.Text.Json;
using System.Text.Json.Serialization;

namespace ATCX.Speech.Doubao;

public static class ControllerVoiceStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static async Task<ControllerVoiceAssignments> LoadAsync(
        string path, CancellationToken cancellationToken = default)
    {
        var assignments = new ControllerVoiceAssignments();
        if (!File.Exists(path)) return assignments;
        await using var stream = File.OpenRead(path);
        var selections = await JsonSerializer.DeserializeAsync<ControllerSeatVoiceSelection[]>(
            stream, JsonOptions, cancellationToken)
            ?? throw new InvalidDataException("Invalid voice settings.");
        foreach (var selection in selections)
            assignments.SetSelection(selection);
        return assignments;
    }

    public static async Task SaveAsync(string path, ControllerVoiceAssignments assignments,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(assignments);
        path = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = File.Create(temporary))
                await JsonSerializer.SerializeAsync(stream, assignments.Selections.ToArray(),
                    JsonOptions, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }
}
