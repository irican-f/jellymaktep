namespace JellyMaktep.Friends;

/// <summary>A request from <see cref="From"/> to <see cref="To"/>; a friendship once accepted.</summary>
public sealed class FriendLink
{
    public Guid From { get; set; }

    public Guid To { get; set; }

    public DateTime Created { get; set; }

    public DateTime? AcceptedAt { get; set; }

    /// <summary>Declined: hidden from <see cref="To"/>, still "sent" for <see cref="From"/>, and blocks a new request for 30 days.</summary>
    public DateTime? DeclinedAt { get; set; }

    /// <summary>The sender cancelled a declined request: gone for them too, the block stays.</summary>
    public bool Cancelled { get; set; }

    internal bool IsPending => AcceptedAt == null && DeclinedAt == null;

    /// <summary>What the sender sees as "sent": pending, or declined without their knowing.</summary>
    internal bool ShowsAsSent => AcceptedAt == null && !Cancelled;
}

public enum Relation
{
    None,
    Friend,
    Sent,
    Received,
}

public enum RequestOutcome
{
    /// <summary>New request: notify the other user.</summary>
    Requested,

    /// <summary>Already sent (or silently blocked by a decline): nothing to do.</summary>
    AlreadySent,

    AlreadyFriends,

    /// <summary>The other user had asked me: now friends, notify them.</summary>
    Accepted,
}

public sealed record FriendEntry(Guid UserId, DateTime Since);

public sealed record FriendLists(List<FriendEntry> Friends, List<FriendEntry> Received, List<FriendEntry> Sent);

/// <summary>Every friendship and request of the server in one JSON file, written atomically.</summary>
public sealed class FriendStore(string folder)
{
    public static readonly TimeSpan DeclineBlock = TimeSpan.FromDays(30);

    // ponytail: one file and one lock for the whole server; fine for a home server's handful of users.
    private readonly Lock _gate = new();

    private string FilePath => Path.Combine(folder, "friends.json");

    public Relation RelationOf(Guid me, Guid other, DateTime now)
    {
        lock (_gate)
        {
            return RelationOf(Load(now), me, other);
        }
    }

    /// <summary>When the two became friends, or null.</summary>
    public DateTime? FriendsSince(Guid a, Guid b, DateTime now)
    {
        lock (_gate)
        {
            var links = Load(now);
            return Find(links, a, b)?.AcceptedAt ?? Find(links, b, a)?.AcceptedAt;
        }
    }

    /// <summary>Only the user themselves and their accepted friends see anything of theirs.</summary>
    public bool CanSee(Guid viewer, Guid owner, DateTime now) => viewer == owner || RelationOf(viewer, owner, now) == Relation.Friend;

    public FriendLists Lists(Guid me, DateTime now)
    {
        lock (_gate)
        {
            var links = Load(now);
            return new FriendLists(
                links.Where(l => l.AcceptedAt != null && (l.From == me || l.To == me))
                    .Select(l => new FriendEntry(l.From == me ? l.To : l.From, l.AcceptedAt!.Value)).ToList(),
                links.Where(l => l.To == me && l.IsPending).Select(l => new FriendEntry(l.From, l.Created)).ToList(),
                links.Where(l => l.From == me && l.ShowsAsSent).Select(l => new FriendEntry(l.To, l.Created)).ToList());
        }
    }

    public RequestOutcome Request(Guid me, Guid other, DateTime now)
    {
        if (me == other)
        {
            throw new ArgumentException("Cannot befriend oneself.", nameof(other));
        }

        lock (_gate)
        {
            var links = Load(now);
            if (RelationOf(links, me, other) == Relation.Friend)
            {
                return RequestOutcome.AlreadyFriends;
            }

            var forward = Find(links, me, other);
            if (Find(links, other, me) is { } reverse)
            {
                if (reverse.ShowsAsSent)
                {
                    // They asked me (maybe I declined it quietly): asking back makes us friends.
                    reverse.AcceptedAt = now;
                    reverse.DeclinedAt = null;
                    if (forward != null)
                    {
                        links.Remove(forward);
                    }

                    Save(links);
                    return RequestOutcome.Accepted;
                }

                links.Remove(reverse); // I declined them and they gave up: no longer in the way.
            }

            if (forward != null)
            {
                // Pending, or declined less than 30 days ago: discreetly "sent" again, nobody notified.
                forward.Cancelled = false;
                Save(links);
                return RequestOutcome.AlreadySent;
            }

            links.Add(new FriendLink { From = me, To = other, Created = now });
            Save(links);
            return RequestOutcome.Requested;
        }
    }

    /// <summary>Accepts the pending request <paramref name="from"/> sent me.</summary>
    public bool Accept(Guid me, Guid from, DateTime now) => Update(now, links =>
    {
        if (Find(links, from, me) is not { IsPending: true } link)
        {
            return false;
        }

        link.AcceptedAt = now;
        return true;
    });

    /// <summary>Declines quietly: the sender still sees it as sent, and cannot ask again for 30 days.</summary>
    public bool Decline(Guid me, Guid from, DateTime now) => Update(now, links =>
    {
        if (Find(links, from, me) is not { IsPending: true } link)
        {
            return false;
        }

        link.DeclinedAt = now;
        return true;
    });

    /// <summary>Cancels my request to <paramref name="to"/>. A declined one keeps its block.</summary>
    public bool Cancel(Guid me, Guid to, DateTime now) => Update(now, links =>
    {
        if (Find(links, me, to) is not { ShowsAsSent: true } link)
        {
            return false;
        }

        if (link.IsPending)
        {
            links.Remove(link);
        }
        else
        {
            link.Cancelled = true;
        }

        return true;
    });

    public bool Remove(Guid me, Guid other, DateTime now) => Update(now, links =>
        links.RemoveAll(l => l.AcceptedAt != null && ((l.From == me && l.To == other) || (l.From == other && l.To == me))) > 0);

    private static Relation RelationOf(List<FriendLink> links, Guid me, Guid other) =>
        Find(links, me, other) is { AcceptedAt: not null } || Find(links, other, me) is { AcceptedAt: not null } ? Relation.Friend
        : Find(links, me, other) is { ShowsAsSent: true } ? Relation.Sent
        : Find(links, other, me) is { IsPending: true } ? Relation.Received
        : Relation.None;

    private static FriendLink? Find(List<FriendLink> links, Guid from, Guid to) => links.FirstOrDefault(l => l.From == from && l.To == to);

    private bool Update(DateTime now, Func<List<FriendLink>, bool> change)
    {
        lock (_gate)
        {
            var links = Load(now);
            var changed = change(links);
            if (changed)
            {
                Save(links);
            }

            return changed;
        }
    }

    /// <summary>Declines older than 30 days are forgotten on read.</summary>
    private List<FriendLink> Load(DateTime now)
    {
        var links = JsonFile.Read<List<FriendLink>>(FilePath) ?? new();
        links.RemoveAll(l => now - l.DeclinedAt >= DeclineBlock);
        return links;
    }

    private void Save(List<FriendLink> links) => JsonFile.Write(FilePath, links);
}
