namespace XtremeAgentDeck.Presentation;

/// <summary>
/// Making a ticket from a session: a short form in the session's details, prefilled from the session, opened from its
/// card or its details. The host files the ticket with its own connection and ties it to the card on every device.
/// </summary>
public partial record BoardModel
{
    /// <summary>The session the ticket form is for; blank when it is closed.</summary>
    public IState<string> TicketFormFor => State<string>.Value(this, () => "");

    /// <summary>True while the form shows: it belongs to the card whose details are open.</summary>
    public IFeed<bool> TicketFormOpen => Feed.Combine(TicketFormFor, OpenCardId).Select(x => x.Item1.Length > 0 && x.Item1 == x.Item2);

    /// <summary>True while the conversation shows in the details: the form takes its place while it is open.</summary>
    public IFeed<bool> TicketFormClosed => TicketFormOpen.Select(open => !open);

    /// <summary>The ticket's summary.</summary>
    public IState<string> TicketTitle => State<string>.Value(this, () => "");

    /// <summary>The ticket's text.</summary>
    public IState<string> TicketDescription => State<string>.Value(this, () => "");

    /// <summary>The project, by key; blank for the project reports go to.</summary>
    public IState<string> TicketProject => State<string>.Value(this, () => "");

    /// <summary>The issue type.</summary>
    public IState<string> TicketIssueType => State<string>.Value(this, () => TicketDraft.DefaultIssueType);

    /// <summary>The labels, as typed: separated by commas or spaces.</summary>
    public IState<string> TicketLabels => State<string>.Value(this, () => "");

    /// <summary>How making the ticket went, or what is missing.</summary>
    public IState<string> TicketMessage => State<string>.Value(this, () => "");

    /// <summary>The new ticket's key, once it is made.</summary>
    public IState<string> TicketCreatedKey => State<string>.Value(this, () => "");

    /// <summary>A link to the new ticket.</summary>
    public IState<string> TicketCreatedUrl => State<string>.Value(this, () => "");

    /// <summary>True once the ticket is made: the form shows its key with a link.</summary>
    public IFeed<bool> HasCreatedTicket => TicketCreatedKey.Select(k => k.Length > 0);

    /// <summary>The link to the new ticket, when it is a web address.</summary>
    public IFeed<Uri> TicketCreatedLink => TicketCreatedUrl.Select(u => Uri.TryCreate(u, UriKind.Absolute, out var uri) ? uri : null!);

    /// <summary>The issue types to pick from with one click; any other can be typed.</summary>
    public IImmutableList<string> TicketIssueTypes => TicketDraft.IssueTypes;

    /// <summary>The default labels and the ones used lately, kept on this device.</summary>
    public IState<TicketSettings> TicketLabelSettings =>
        State.Async(this, async ct => await Settings.LoadAsync(TicketSettings.Section, new TicketSettings(), ct));

    /// <summary>
    /// The labels to suggest: the ones used lately here, the defaults, and those on the tickets in the feed, matching
    /// what is being typed and not chosen yet.
    /// </summary>
    public IListFeed<string> TicketLabelSuggestions => Feed.Combine(TicketLabels, TicketLabelSettings, FeedSnapshots)
        .Select(x => (IImmutableList<string>)TicketDraft.Suggest(x.Item1,
            [.. x.Item2?.RecentLabels ?? [], .. x.Item2?.DefaultLabels ?? [], .. (x.Item3?.Items ?? []).SelectMany(i => i.Labels)]))
        .AsListFeed();

    /// <summary>The labels as the ticket will carry them, one by one: how what was typed is read.</summary>
    public IFeed<string> TicketLabelsPreview => TicketLabels.Select(text => TicketDraft.ParseLabels(text) is { IsEmpty: false } labels
        ? $"Labels: {TicketDraft.LabelsText(labels)}"
        : "No labels");

    /// <summary>What new tickets start with: the default labels, or how to set them.</summary>
    public IFeed<string> TicketDefaultsText => TicketLabelSettings.Select(s => s is { DefaultLabels.IsEmpty: false }
        ? $"New tickets start with: {TicketDraft.LabelsText(s.DefaultLabels)}."
        : "No default labels yet.");

    /// <summary>
    /// Opens the form for a session, from its card or its details: the details open beside it, and the form is filled
    /// in from the session.
    /// </summary>
    public async ValueTask OpenTicketForm(string id, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(id))
        {
            return;
        }

        if (await OpenCardId != id)
        {
            await OpenCard(id, ct);
        }

        var card = (await Marked)?.FirstOrDefault(c => c.Id == id);
        if (card is null)
        {
            return;
        }

        var latest = "";
        try
        {
            var details = await Source.GetDetailsAsync(card, ct);
            latest = details.Messages.FirstOrDefault(m => m.IsAgent)?.Text ?? "";
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // The form still opens with what the card says; the latest summary is only a help.
        }

        var scope = await Scope;
        var project = scope is { IsAll: false } && scope.KeyPrefixes.FirstOrDefault() is { } prefix ? prefix.TrimEnd('-') : "";
        var settings = await TicketLabelSettings ?? new TicketSettings();
        var draft = TicketDraft.For(card, latest, project, settings.DefaultLabels);
        await TicketTitle.UpdateAsync(_ => draft.Title, ct);
        await TicketDescription.UpdateAsync(_ => draft.Description, ct);
        await TicketProject.UpdateAsync(_ => draft.Project, ct);
        await TicketIssueType.UpdateAsync(_ => draft.IssueType, ct);
        await TicketLabels.UpdateAsync(_ => TicketDraft.LabelsText(draft.Labels), ct);
        await TicketMessage.UpdateAsync(_ => "", ct);
        await TicketCreatedKey.UpdateAsync(_ => "", ct);
        await TicketCreatedUrl.UpdateAsync(_ => "", ct);
        await TicketFormFor.UpdateAsync(_ => id, ct);
    }

    /// <summary>Closes the form.</summary>
    public async ValueTask CloseTicketForm(CancellationToken ct) => await TicketFormFor.UpdateAsync(_ => "", ct);

    /// <summary>Picks an issue type.</summary>
    public async ValueTask PickTicketIssueType(string type, CancellationToken ct) => await TicketIssueType.UpdateAsync(_ => type ?? "", ct);

    /// <summary>Adds a suggested label: in place of the one being typed, or after the others.</summary>
    public async ValueTask AddTicketLabel(string label, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(label))
        {
            await TicketLabels.UpdateAsync(text => TicketDraft.WithLabel(text, label), ct);
        }
    }

    /// <summary>Makes the labels in the form the ones every new ticket starts with.</summary>
    public async ValueTask SaveTicketDefaultLabels(CancellationToken ct)
    {
        var labels = TicketDraft.ParseLabels(await TicketLabels);
        var settings = (await TicketLabelSettings ?? new TicketSettings()) with { DefaultLabels = labels };
        await Settings.SaveAsync(TicketSettings.Section, settings, ct);
        await TicketLabelSettings.UpdateAsync(_ => settings, ct);
        await TicketMessage.UpdateAsync(_ => labels.IsEmpty
            ? "New tickets start with no labels."
            : $"New tickets start with: {TicketDraft.LabelsText(labels)}.", ct);
    }

    /// <summary>
    /// Asks the host to make the ticket. It files it with its own connection, ties it to the card, and answers with the
    /// new key and a link; anything that stopped it shows here.
    /// </summary>
    public async ValueTask CreateTicket(CancellationToken ct)
    {
        var id = await TicketFormFor ?? "";
        if (id.Length == 0)
        {
            return;
        }

        var title = (await TicketTitle ?? "").Trim();
        if (title.Length == 0)
        {
            await TicketMessage.UpdateAsync(_ => "Give the ticket a summary.", ct);
            return;
        }

        var labels = TicketDraft.ParseLabels(await TicketLabels);
        var draft = new TicketDraft(title, await TicketDescription ?? "", await TicketProject ?? "", await TicketIssueType ?? "", labels);
        await TicketMessage.UpdateAsync(_ => "Creating…", ct);
        await TicketCreatedKey.UpdateAsync(_ => "", ct);
        var result = await Runtime.Link.SendAsync(new CreateTicketCommand(id, draft), ct);
        if (!result.Succeeded)
        {
            await TicketMessage.UpdateAsync(_ => result.Message, ct);
            return;
        }

        var settings = (await TicketLabelSettings ?? new TicketSettings()).Used(labels);
        await TicketLabelSettings.UpdateAsync(_ => settings, ct);
        await Settings.SaveAsync(TicketSettings.Section, settings, ct);
        await TicketCreatedUrl.UpdateAsync(_ => result.Url, ct);
        await TicketCreatedKey.UpdateAsync(_ => result.Key, ct);
        await TicketMessage.UpdateAsync(_ => $"{result.Message} It shows on the card.", ct);
    }
}
