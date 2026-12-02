namespace FactionsUI;

/// <summary>
/// The SIG readout's value and whether it may still be shown, without SE. The server sends a value
/// only for a seated player, about every five seconds; the client used to keep the last one until
/// the session ended, so on foot, in another ship before its first sample, and after a link reset
/// the HUD showed a number that described nothing (FAC-569, audit HUD-4).
///
/// <para>A reading belongs to the grid the player sat in when it arrived, and goes stale after
/// <see cref="StaleSeconds"/> without a refresh: three missed samples, the way the status panel
/// clears itself.</para>
/// </summary>
internal sealed class SignatureReading
{
    internal const double StaleSeconds = 15.0;

    private double _value;
    private double _at;
    private long _gridId;

    /// <summary>A sample from the server. A non-positive value means the server could not resolve
    /// the grid and is ignored, as before.</summary>
    public void Accept(double value, double nowSeconds, long seatedGridId)
    {
        if (value <= 0 || seatedGridId == 0) return;
        _value = value;
        _at = nowSeconds;
        _gridId = seatedGridId;
    }

    /// <summary>What to draw now: zero when not seated, seated in a different grid from the one the
    /// reading came from, or when the reading is stale.</summary>
    public double Current(double nowSeconds, long seatedGridId)
    {
        if (_value <= 0 || seatedGridId == 0 || seatedGridId != _gridId) return 0;
        if (nowSeconds - _at > StaleSeconds) return 0;
        return _value;
    }

    public void Clear()
    {
        _value = 0;
        _at = 0;
        _gridId = 0;
    }
}
