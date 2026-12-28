namespace XtremeAgentDeck.Tests;

/// <summary>
/// Made-up secrets in the shapes the masker looks for. Each is put together from pieces when the tests run,
/// so the source never holds a whole key-shaped string for a secret scanner to flag. None of them is real.
/// </summary>
internal static class SampleSecrets
{
    public static string AnthropicKey => "sk-" + "ant-" + "api03-AbCdEfGhIjKlMnOpQrStUvWxYz0123456789";

    public static string GitHubToken => "gh" + "p_" + "0123456789abcdefghijklmnopqrstuvwxyzAB";

    public static string AwsKeyId => "AK" + "IA" + "IOSFODNN7EXAMPLE";

    public static string SlackToken => "xo" + "xb-" + "1234567890-abcdefghijklmn";

    public static string GoogleKey => "AI" + "za" + "SyA1234567890abcdefghijklmnopqrstuv";

    public static string StripeKey => "sk" + "_live_" + "0000demo0000demo0000demo";

    public static string AtlassianToken => "ATA" + "TT" + "3xFfGF0abcdefghijklmnopqrstuvwxyz";

    public static string Jwt => "ey" + "JhbGciOiJIUzI1NiJ9" + "." + "ey" + "JzdWIiOiIxMjM0NTY3ODkwIn0" + "." + "dozjgNryP4J3jVmNHl0w5N_XgL0n3I9PlFUP0THsR8U";

    public static string PrivateKey => "-----BEGIN OPENSSH " + "PRIVATE KEY-----\nb3BlbnNzaC1rZXktdjEAAAAABG5vbmUAAAAEbm9uZQ\nAAAAAAABAAAAMwAAAAtzc2gtZW\n-----END OPENSSH " + "PRIVATE KEY-----";
}
