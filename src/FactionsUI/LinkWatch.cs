namespace FactionsUI;

/// <summary>Where this client stands with the server behind the session. Kept apart from the
/// feature grant: a refused or unanswered link and a server that never offered a feature look the
/// same from inside a feature, and only this tells them apart.</summary>
internal enum LinkState
{
    /// <summary>No hello sent yet: no multiplayer session, or the session is still coming up.</summary>
    Waiting,
    /// <summary>At least one hello sent, no answer yet, tries left.</summary>
    Linking,
    Linked,
    /// <summary>Every try went unanswered: a server without Factions, or one that did not hear.</summary>
    NoAnswer,
    /// <summary>Refused across a protocol mismatch. The server shows the player its own notice.</summary>
    RefusedProtocol,
    /// <summary>Refused for any other reason (unreadable or malformed hello).</summary>
    Refused,
}

/// <summary>What <see cref="LinkWatch.Tick"/> asks the caller to do this update.</summary>
internal enum LinkStep
{
    None,
    /// <summary>Send a hello now.</summary>
    Send,
    /// <summary>The last hello went unanswered for a full interval: say so, once.</summary>
    GaveUp,
}

/// <summary>
/// The uplink's retry schedule, without SE: five hellos five seconds apart, then one more interval
/// for the last to be answered, then <see cref="LinkState.NoAnswer"/>. Before FAC-569 the client
/// stopped there in silence and nothing on screen said the plugin was off for this server (audit
/// HUD-3). <see cref="Retry"/> re-arms it from the M key.
/// </summary>
internal sealed class LinkWatch
{
    internal const int RetryIntervalTicks = 300;   // ~5 s at 60 ticks/s
    internal const int MaxAttempts = 5;

    private int _tick;
    private int _waitTicks;

    public LinkState State { get; private set; } = LinkState.Waiting;
    public int Attempts { get; private set; }
    public string RefusalReason { get; private set; }

    /// <summary>One update. <paramref name="canSend"/> is whether a multiplayer session with a local
    /// player exists; a tick without one is not a try, so single player never reaches
    /// <see cref="LinkState.NoAnswer"/>.</summary>
    public LinkStep Tick(bool canSend)
    {
        if (State != LinkState.Waiting && State != LinkState.Linking) return LinkStep.None;
        if (Attempts >= MaxAttempts)
        {
            if (++_waitTicks < RetryIntervalTicks) return LinkStep.None;
            State = LinkState.NoAnswer;
            return LinkStep.GaveUp;
        }
        // Retry rather than send once: the first ticks of a session can precede a usable
        // multiplayer/player state, and a lost hello would otherwise never be retried.
        if (_tick++ % RetryIntervalTicks != 0) return LinkStep.None;
        if (!canSend) return LinkStep.None;
        Attempts++;
        State = LinkState.Linking;
        return LinkStep.Send;
    }

    public void Granted()
    {
        State = LinkState.Linked;
        RefusalReason = null;
    }

    /// <summary>A refusal is final until the server changes: hammering it would change nothing.</summary>
    public void Refused(bool protocol, string reason)
    {
        State = protocol ? LinkState.RefusedProtocol : LinkState.Refused;
        RefusalReason = reason;
    }

    /// <summary>Back to the start: the server behind the session changed.</summary>
    public void Reset()
    {
        State = LinkState.Waiting;
        Attempts = 0;
        RefusalReason = null;
        _tick = 0;
        _waitTicks = 0;
    }

    /// <summary>Another five tries, after the last round went unanswered. A refusal is not retried
    /// and a link in progress is left alone. True when it re-armed.</summary>
    public bool Retry()
    {
        if (State != LinkState.NoAnswer) return false;
        Reset();
        return true;
    }
}
