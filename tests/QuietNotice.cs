// Capture the worker error message in the test directory instead of showing a modal dialog.
using System.IO;
internal static class MessageBox
{
    public static void Show(string text, string title, System.Windows.Forms.MessageBoxButtons b, System.Windows.Forms.MessageBoxIcon i)
    {
        File.WriteAllText(Path.Combine(System.Environment.CurrentDirectory,"notice.log"),text);
    }
}
