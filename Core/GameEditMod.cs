using Ck3MapGen.Emit;
using Ck3MapGen.Io;

namespace Ck3MapGen.Core;

/// <summary>
/// The mod the base game's edits are saved into (<see cref="LoadedWorld.OpenGame"/>): an ordinary
/// mod, not a total conversion, holding only the files that were changed. Each one is a whole
/// copy of the game's file of the same path, which the game then loads in its place.
///
/// Ownership follows the rule in <see cref="RunLog.WroteFolder"/>: a folder is written into only
/// when it is new, empty, or carries this tool's own marker, never because it has a descriptor.
/// The marker is not <c>proctool.txt</c>, because that one says a world was generated here and
/// would offer "regenerate" on a folder that was never generated.
/// </summary>
public static class GameEditMod
{
    public const string MarkerFile = "proctool_game_edits.txt";
    private const string MarkerHeader = "CK3 Procedural Map Tool — edits to the base game";

    /// <summary>Whether this tool made <paramref name="dir"/> to hold edits to the base game.</summary>
    public static bool Owns(string dir)
    {
        string marker = Path.Combine(dir, MarkerFile);
        return File.Exists(marker) && File.ReadLines(marker).FirstOrDefault(l => !l.StartsWith('#')) == MarkerHeader;
    }

    /// <summary>
    /// Throws unless <paramref name="dir"/> may become, or already is, a game-edit mod: it does not
    /// exist yet, is empty, or is one this tool made.
    /// </summary>
    public static void CheckTarget(string dir)
    {
        if (!Directory.Exists(dir) || !Directory.EnumerateFileSystemEntries(dir).Any() || Owns(dir)) return;
        throw new IOException($"{dir} already holds something this tool did not make. Choose a new or empty folder for the edits.");
    }

    /// <summary>
    /// Writes the descriptor, the launcher's copy beside the folder, and the marker, when the
    /// folder does not have them yet. Called by the first save; opening writes nothing.
    /// </summary>
    public static void EnsureMod(string dir, string name)
    {
        CheckTarget(dir);
        Directory.CreateDirectory(dir);
        string marker = Path.Combine(dir, MarkerFile);
        if (!File.Exists(marker))
            File.WriteAllText(marker, MarkerHeader + "\n\nThe files in this mod are copies of the base game's, edited in the world editor.\n"
                + "Each takes the place of the game file at the same path. Delete one to go back to the game's.\n");
        string descriptorPath = Path.Combine(dir, "descriptor.mod");
        if (File.Exists(descriptorPath)) return;

        string descriptor =
            $$"""
              version="1.0.0"
              tags={
              	"Historical"
              }
              name="{{name}}"
              supported_version="{{ModWriter.SupportedVersion}}"

              """;
        ParadoxText.WriteBom(descriptorPath, descriptor);
        // The launcher's copy only where the launcher looks: a folder elsewhere (a scratch test)
        // gets no stray .mod file beside it.
        string folder = Path.GetFileName(dir.TrimEnd(Path.DirectorySeparatorChar));
        if (Path.GetDirectoryName(Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar)) is { } parent
            && string.Equals(Path.GetFullPath(parent).TrimEnd(Path.DirectorySeparatorChar),
                Path.GetFullPath(GameLocator.FindModRoot()).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
            ParadoxText.WriteBom(Path.Combine(parent, $"{folder}.mod"), descriptor.TrimEnd() + $"\npath=\"{dir.Replace('\\', '/')}\"\n");
    }
}
