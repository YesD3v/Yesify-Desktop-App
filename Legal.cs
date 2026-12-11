// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.Diagnostics;
using System.IO;
using System.Text;
using Yesify.Services;

namespace Yesify;

/// <summary>
/// Yesify's license and the notices of the libraries in it. They're carried inside the exe (it's all that's
/// handed out) and opened as text files from Settings, About.
/// </summary>
internal static class Legal
{
    /// <summary>Opens "license" (the notice, then the GPL in full) or "libraries".</summary>
    public static void Open(string what)
    {
        var (name, parts) = what == "libraries"
            ? ("Yesify third-party notices.txt", new[] { "THIRD-PARTY-NOTICES" })
            : ("Yesify license.txt", new[] { "NOTICE", "LICENSE" });
        var file = Path.Combine(Storage.LocalDir, "legal", name);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, string.Join("\r\n\r\n\r\n", parts.Select(Read)), Encoding.UTF8);
        Process.Start(new ProcessStartInfo(file) { UseShellExecute = true })?.Dispose();
    }

    internal static string Read(string name)
    {
        using var stream = typeof(Legal).Assembly.GetManifestResourceStream(name) ?? throw new FileNotFoundException(name);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().ReplaceLineEndings("\r\n");
    }
}
