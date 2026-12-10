namespace TeachingStudio.Core.Alerts;

/// <summary>What can happen. On Twitch people follow for free and subscribe for money; on YouTube they subscribe for free and become members for money.</summary>
public enum ChannelEventKind { Follow, Subscribe, StillSubscribed, Gift, Cheer, Raid, Member, StillMember, GiftMember, Send }

/// <summary>Something that happened on the channel.</summary>
/// <param name="Kind">What it was.</param>
/// <param name="Name">Who did it; null when they don't want to be named.</param>
/// <param name="Amount">Months, subscriptions, bits or viewers.</param>
/// <param name="Message">What they wrote with it.</param>
public sealed record ChannelEvent(ChannelEventKind Kind, string? Name, int Amount = 0, string Message = "")
{
    /// <summary>The sum that was sent, as people read it: "$5.00".</summary>
    public string Money { get; init; } = "";
}

/// <summary>What viewers read in an alert. "{n}" is the number and "{money}" the sum; two texts with a line between are for one and for more.</summary>
public sealed record AlertTexts(string Follow, string Subscribe, string StillSubscribed, string Gift, string Cheer, string Raid,
    string Member, string StillMember, string GiftMember, string Send, string Somebody)
{
    public static readonly AlertTexts English = new("is following now", "subscribed", "subscribed for 1 month|subscribed for {n} months",
        "gave a subscription|gave {n} subscriptions", "cheered 1 bit|cheered {n} bits", "came over with 1 viewer|came over with {n} viewers",
        "became a member", "has been a member for 1 month|has been a member for {n} months", "gave a membership|gave {n} memberships", "sent {money}", "Somebody");

    public string Of(ChannelEvent e) => Count(e.Kind switch
    {
        ChannelEventKind.Follow => Follow,
        ChannelEventKind.Subscribe => Subscribe,
        ChannelEventKind.StillSubscribed => StillSubscribed,
        ChannelEventKind.Gift => Gift,
        ChannelEventKind.Cheer => Cheer,
        ChannelEventKind.Raid => Raid,
        ChannelEventKind.Member => Member,
        ChannelEventKind.StillMember => StillMember,
        ChannelEventKind.GiftMember => GiftMember,
        _ => Send,
    }, e.Amount).Replace("{money}", e.Money);

    private static string Count(string text, int n)
    {
        var forms = text.Split('|');
        return (n == 1 ? forms[0] : forms[^1]).Replace("{n}", n.ToString("N0", System.Globalization.CultureInfo.InvariantCulture).Replace(',', '\u202F'));
    }
}
