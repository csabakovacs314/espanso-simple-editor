using EspansoEditor.Core.Model;
using EspansoEditor.Core.Yaml;

namespace EspansoEditor.Core.Saving;

/// <summary>The "snipconv resave" step: writes a re-saved copy of a match file somewhere else, never over the original.</summary>
internal static class Resave
{
    /// <summary>Why the output path cannot be used, or null when it can.</summary>
    public static string? CheckOutput(string inputPath, string outputPath)
    {
        if (string.IsNullOrWhiteSpace(outputPath)) return "No output file given.";
        if (SaveService.SamePath(inputPath, outputPath))
            return "The output file is the input file. snipconv never changes your files, so give a different output path.";
        if (Directory.Exists(outputPath)) return "The output path is a folder. Give a file name.";
        return null;
    }

    /// <summary>
    /// Writes the re-saved text (with the input's line endings and byte-order mark) when the re-save test passed.
    /// Returns null when written, else why nothing was written.
    /// </summary>
    public static string? Write(MatchFile f, RewriteResult rewrite, string? verifyProblem, string inputPath, string outputPath)
    {
        if (CheckOutput(inputPath, outputPath) is { } bad) return bad;
        if (verifyProblem != null) return "The re-save test failed, so nothing was written.";
        SaveService.WriteDurably(outputPath, SaveService.Encode(rewrite.RawText, f.HasBom));
        return null;
    }
}
