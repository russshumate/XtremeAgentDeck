namespace XtremeAgentDeck.Tests;

/// <summary>The details panel shows the home folder as "~", so a shared screen doesn't show a user name.</summary>
public class ShortFolderTests
{
    [TestCase(@"C:\Users\sam\code\shop", @"C:\Users\sam", @"~\code\shop")]
    [TestCase(@"c:\users\SAM\code", @"C:\Users\sam\", @"~\code")]
    [TestCase(@"C:\Users\samantha\code", @"C:\Users\sam", @"C:\Users\samantha\code")]
    [TestCase("/home/sam/api", "/home/sam", "~/api")]
    [TestCase(@"D:\work\shop", @"C:\Users\sam", @"D:\work\shop")]
    public void The_home_folder_becomes_a_tilde(string folder, string home, string expected) =>
        SessionDetails.ShortFolder(folder, home).Should().Be(expected);
}
