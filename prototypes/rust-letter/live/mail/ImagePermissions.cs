using System.Net.Mail;

namespace Letter;

internal sealed partial class MailEngine
{
    // The allow-list is separate from client-editable options and keyed by the
    // receiving account. Only an address from the actual open message can be added.
    internal static string ImageAddress(string? raw)
    {
        if (raw is not { Length: > 2 and <= 254 } || raw.Any(c => char.IsWhiteSpace(c) ||
            char.IsControl(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format) ||
            !MailAddress.TryCreate(raw, out var address) || address.Address != raw ||
            address.DisplayName.Length != 0 || !address.Host.Contains('.') || address.Host.EndsWith('.')) return "";
        return raw.ToLowerInvariant();
    }

    string SenderForImages(Loaded view) => Demo || direct == null || view.Body.Item.IsDraft
        ? "" : ImageAddress(view.Body.Item.From.Address);

    string[] ImageSenders(string account) => settings.ImageSenders?.GetValueOrDefault(account) ?? [];

    Prefs WithImageSenders(string account, string[] senders)
    {
        var rules = new Dictionary<string, string[]>(settings.ImageSenders ?? [], StringComparer.Ordinal);
        if (senders.Length == 0) rules.Remove(account);
        else rules[account] = senders;
        return settings with { ImageSenders = rules.Count == 0 ? null : rules };
    }

    static bool SameView(Loaded? view, Request r) =>
        view != null && view.Account == r.Account && view.Body.Item.Id == r.Key && view.Body.Item.Folder == r.Folder;

    void ResetImageAccess()
    {
        reader?.Cancel();
        if (current != null) current = current with
        {
            Route = "vpn", State = "pending", Pictures = new(), Attempted = null, Tunnel = null
        };
    }

    object ChangeImageRule(Request r)
    {
        lock (gate)
        {
            Known(r.Account);
            string address = ImageAddress(r.Query);
            if (Demo || direct == null || address == "" || r.Mode is not ("allow" or "remove"))
                throw new LetterException("Choose a valid sender.");
            var allowed = r.Mode == "allow";
            if (allowed && (!SameView(current, r) || !current!.HasRemote || SenderForImages(current) != address ||
                            current.State == "disabled" || (bool?)settings.Options?["privatePictures"] == false))
                throw new LetterException("Open the message again before allowing images from this address.");

            var senders = ImageSenders(r.Account).ToHashSet(StringComparer.Ordinal);
            if (allowed) senders.Add(address);
            else senders.Remove(address);
            var updated = senders.Order(StringComparer.Ordinal).ToArray();
            var next = WithImageSenders(r.Account, updated);
            vault.Save("preferences", next);
            settings = next;
            if (current?.Account == r.Account && SenderForImages(current) == address)
            {
                if (!allowed) ResetImageAccess();
                else reader?.Cancel();
            }
            return new { address, allowed, senders = updated };
        }
    }

    Loaded ChooseImages(Loaded view, Request r, string[] urls)
    {
        bool enabled = !Demo && r.Images && (bool?)settings.Options?["privatePictures"] != false;
        if (!enabled) return view with
        {
            Pictures = new(), State = "disabled", Attempted = null, Tunnel = null, Route = "vpn", HasRemote = urls.Length != 0
        };

        var sender = SenderForImages(view);
        bool once = direct != null && (view.Route == "once" ||
            (r.ImageAction == "once" && r.Cached && SameView(current, r) && view.HasRemote && view.State != "disabled"));
        string route = sender.Length > 0 && ImageSenders(r.Account).Contains(sender) ? "sender" : once ? "once" : "vpn";
        if (route != view.Route)
        {
            // Retain already displayed pixels when the reader opts in. Never copy
            // a directly fetched image back into a protected view or VPN cache.
            view = view with
            {
                Route = route, State = "pending", Pictures = route == "vpn" ? new() : view.Pictures,
                Attempted = null, Tunnel = null
            };
        }
        if (view.Tunnel != null && !view.Tunnel.Equals(images.Connection))
        {
            pictureMemory.Clear();
            view = view with { Pictures = new(), State = "pending", Attempted = null, Tunnel = null };
        }
        if (view.State == "disabled" || r.ImageAction is "retry" or "once" || urls.Any(url => view.Attempted?.Contains(url) != true))
            view = view with { State = "pending" };
        return view with { HasRemote = urls.Length != 0 };
    }
}
