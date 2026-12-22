namespace LogExpert.UI.Tests;

internal static class ClipboardText
{
    // Programs that sync the clipboard, such as the remote desktop client, open it right after every copy.
    // Clipboard.GetText returns an empty string while they do.
    public static string Read ()
    {
        for (var i = 0; i < 200; i++)
        {
            var text = Clipboard.GetText();
            if (text.Length > 0)
            {
                return text;
            }

            Thread.Sleep(10);
        }

        return string.Empty;
    }
}