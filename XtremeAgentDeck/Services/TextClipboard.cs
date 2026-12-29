using Windows.ApplicationModel.DataTransfer;

namespace XtremeAgentDeck.Services;

/// <summary>Puts text on the system clipboard. While the app runs its own UI checks it only keeps the text, so a check run never replaces what you copied.</summary>
public static class TextClipboard
{
    /// <summary>The text last copied, for the UI checks.</summary>
    public static string LastCopied { get; private set; } = "";

    /// <summary>Copies text. Call on the UI thread.</summary>
    public static void Copy(string text)
    {
        LastCopied = text;
        if (UiSelfTest.ReportPathFromArgs() is not null)
        {
            return;
        }

        var package = new DataPackage();
        package.SetText(text);
        Clipboard.SetContent(package);
    }
}
