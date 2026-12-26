namespace XtremeAgentDeck.Tests;

/// <summary>Focusing the board on one part of your work.</summary>
public class BoardScopeTests
{
    private static readonly string Code = Path.Combine(Path.GetTempPath(), "scope-tests", "code");
    private static readonly string Shop = Path.Combine(Code, "shop");

    private static readonly BoardScope ShopScope = new("Shop", [Shop], ["SHOP-"]);

    private static SessionCard Card(string folder = "", string title = "Task", string branch = "main", string prompt = "") =>
        new("s", title, "p", branch, "Claude Code", SessionStatus.Working, "", DateTimeOffset.UnixEpoch)
        {
            Folder = folder,
            FirstPrompt = prompt,
        };

    [Test]
    public void Sessions_in_the_repository_or_its_worktrees_belong()
    {
        ShopScope.Includes(Card(Shop)).Should().BeTrue();
        ShopScope.Includes(Card(Path.Combine(Shop, ".claude", "worktrees", "fix-cart"))).Should().BeTrue();
        ShopScope.Includes(Card(Path.Combine(Shop, "src"))).Should().BeTrue();
        ShopScope.Includes(Card(Shop + Path.DirectorySeparatorChar)).Should().BeTrue();
    }

    [Test]
    public void A_folder_that_only_starts_with_the_same_name_does_not_belong()
    {
        ShopScope.Includes(Card(Shop + "-admin")).Should().BeFalse();
        ShopScope.Includes(Card(Path.Combine(Code, "docs"))).Should().BeFalse();
        ShopScope.Includes(Card(Code)).Should().BeFalse();
        ShopScope.Includes(Card("")).Should().BeFalse();
    }

    [Test]
    public void Folder_case_and_separators_do_not_matter_on_windows()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Ignore("Windows paths ignore case.");
        }

        ShopScope.Includes(Card(Shop.ToUpperInvariant().Replace('\\', '/'))).Should().BeTrue();
    }

    [TestCase("SHOP-12 Fix the cart total", "main", "")]
    [TestCase("Fix the cart total", "feature/shop-12-cart-total", "")]
    [TestCase("Fix the cart total", "main", "Please pick up SHOP-12 from the board")]
    [TestCase("(SHOP-7) tidy up", "main", "")]
    public void Sessions_that_mention_a_ticket_key_belong_wherever_they_run(string title, string branch, string prompt)
    {
        ShopScope.Includes(Card(Path.Combine(Code, "elsewhere"), title, branch, prompt)).Should().BeTrue();
    }

    [TestCase("WORKSHOP-12 is someone else's", "main")]
    [TestCase("SHOP- with no number", "main")]
    [TestCase("Shopping list", "feature/shop-cart")]
    public void Text_that_only_looks_like_a_key_does_not_count(string title, string branch)
    {
        ShopScope.Includes(Card(Path.Combine(Code, "elsewhere"), title, branch)).Should().BeFalse();
    }

    [Test]
    public void The_all_scope_takes_every_session()
    {
        BoardScope.All.IsAll.Should().BeTrue();
        BoardScope.All.Includes(Card()).Should().BeTrue();
        BoardScope.All.IncludesTicket("ANY-1").Should().BeTrue();
    }

    [Test]
    public void A_scope_with_only_keys_or_only_repositories_works()
    {
        var keysOnly = new BoardScope("Keys", [], ["SHOP-"]);
        keysOnly.Includes(Card(Shop)).Should().BeFalse();
        keysOnly.Includes(Card(title: "SHOP-3 cart")).Should().BeTrue();

        var folderOnly = new BoardScope("Folder", [Shop], []);
        folderOnly.Includes(Card(Shop)).Should().BeTrue();
        folderOnly.Includes(Card(title: "SHOP-3 cart")).Should().BeFalse();
    }

    [TestCase("SHOP-12", true)]
    [TestCase("shop-12", true)]
    [TestCase(" SHOP-12 ", true)]
    [TestCase("DOCS-4", false)]
    [TestCase("SHOP-12A", false)]
    [TestCase("XSHOP-12", false)]
    public void Tickets_belong_by_their_key(string key, bool belongs)
    {
        ShopScope.IncludesTicket(key).Should().Be(belongs);
    }

    [Test]
    public void The_home_folder_can_be_written_as_a_tilde()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var scope = new BoardScope("Home", ["~/code/shop"], []);

        scope.Includes(Card(Path.Combine(home, "code", "shop", "src"))).Should().BeTrue();
    }

    [Test]
    public void Settings_pick_the_active_scope_or_fall_back_to_everything()
    {
        var settings = new ScopeSettings([ShopScope], "shop");

        settings.Current.Should().BeSameAs(ShopScope, "names match without regard to case");
        settings.Names.Should().Equal(BoardScope.AllName, "Shop");
        (settings with { Active = "Gone" }).Current.IsAll.Should().BeTrue();
        ScopeSettings.None.Current.IsAll.Should().BeTrue();
        ScopeSettings.None.Names.Should().Equal(BoardScope.AllName);
    }

    [Test]
    public async Task The_scopes_file_is_read_and_only_the_active_scope_is_written_back()
    {
        var path = Path.Combine(Path.GetTempPath(), $"scopes-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(path, """
            {
              // Comments and unknown settings are fine.
              "active": "Shop",
              "theme": "dark",
              "scopes": [
                { "name": "Shop", "repositories": ["~/code/shop"], "keyPrefixes": ["SHOP-"], "color": "green" },
                { "name": "", "repositories": ["~/nameless"] },
                { "name": "Empty" },
                { "name": "All sessions", "keyPrefixes": ["ALL-"] }
              ],
            }
            """);
        try
        {
            var store = new JsonFileScopeStore(path);

            var settings = await store.LoadAsync(CancellationToken.None);
            settings.Scopes.Select(s => s.Name).Should().Equal("Shop");
            settings.Current.Name.Should().Be("Shop");
            settings.Current.KeyPrefixes.Should().Equal("SHOP-");

            await store.SaveActiveAsync(null, CancellationToken.None);

            (await store.LoadAsync(CancellationToken.None)).Current.IsAll.Should().BeTrue();
            var text = await File.ReadAllTextAsync(path);
            text.Should().Contain("\"theme\"").And.Contain("\"color\"").And.Contain("~/code/shop");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public async Task A_missing_or_damaged_scopes_file_means_no_scopes()
    {
        var path = Path.Combine(Path.GetTempPath(), $"scopes-{Guid.NewGuid():N}.json");
        var store = new JsonFileScopeStore(path);

        (await store.LoadAsync(CancellationToken.None)).Should().Be(ScopeSettings.None);
        await store.SaveActiveAsync("Shop", CancellationToken.None);
        File.Exists(path).Should().BeFalse("the app never creates the file; the user writes it");

        await File.WriteAllTextAsync(path, "{ not json");
        try
        {
            (await store.LoadAsync(CancellationToken.None)).Scopes.Should().BeEmpty();
        }
        finally
        {
            File.Delete(path);
        }
    }
}
