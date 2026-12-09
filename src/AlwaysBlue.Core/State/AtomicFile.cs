// AlwaysBlue.Core: every persistence path writes a .tmp and swaps it in, so a
// crash mid-write never leaves a half file (the Wrapp/Unwrapped AtomicFile
// pattern, without the WPF dependency).
using System.Text;

namespace AlwaysBlue.State;

public static class AtomicFile
{
    public static void WriteAllText(string path, string content)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        if (File.Exists(path))
        {
            var bak = path + ".bak";
            File.Replace(tmp, path, bak, ignoreMetadataErrors: true);
            try { File.Delete(bak); } catch (IOException) { }
        }
        else
        {
            File.Move(tmp, path);
        }
    }
}
