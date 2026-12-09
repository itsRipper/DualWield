namespace DualWieldLab;

internal enum ArcadeHand { None, Left, Right }

internal struct ArcadeGun
{
    internal bool Live;
    internal bool Ready;
    internal bool Automatic;
    internal double Interval;
}

internal sealed class ArcadeFire
{
    // The left pistol's last round, a malfunction or a dry chamber ends the native loop audio at once so EFT plays the
    // tail.
    internal static bool HoldsLeftLoop(bool holding, bool gameplay, ArcadeGun left)
        => holding && gameplay && left.Automatic && left.Live;

    private ArcadeHand _turn = ArcadeHand.Left, _last = ArcadeHand.None;
    private double _lastLeft = double.NegativeInfinity, _lastRight = double.NegativeInfinity, _lastShot = double.NegativeInfinity;
    private bool _pull, _first, _leftOut, _rightOut;

    internal bool Pulling => _pull;
    internal ArcadeHand Turn => _turn;
    internal ArcadeHand Issued { get; private set; }

    internal void Press() { _pull = true; _first = true; _leftOut = _rightOut = false; }
    internal void Release() { _pull = false; _first = false; }

    internal void Reset()
    {
        Release();
        _turn = ArcadeHand.Left; _last = ArcadeHand.None; Issued = ArcadeHand.None;
        _lastLeft = _lastRight = _lastShot = double.NegativeInfinity;
    }

    internal void Resume(ArcadeHand turn)
    {
        if (turn != ArcadeHand.None) _turn = turn;
    }

    internal ArcadeHand Next(double now, ArcadeGun left, ArcadeGun right, out bool dry)
    {
        dry = false;
        if (!_pull || Issued != ArcadeHand.None) return ArcadeHand.None;
        if (_first)
        {
            ArcadeHand pick = Eligible(_turn, left, right, false) ? _turn
                : Eligible(Other(_turn), left, right, false) ? Other(_turn) : ArcadeHand.None;
            if (pick == ArcadeHand.None)
            {
                dry = !_leftOut && !_rightOut;
                _pull = _first = false;
                return dry ? _turn : ArcadeHand.None;
            }
            return Handed(Due(pick, now, left, right, false) ? pick : ArcadeHand.None);
        }
        ArcadeHand next = Other(_last);
        if (!Eligible(next, left, right, true)) next = Eligible(_last, left, right, true) ? _last : ArcadeHand.None;
        return Handed(next != ArcadeHand.None && Due(next, now, left, right, true) ? next : ArcadeHand.None);
    }

    private ArcadeHand Handed(ArcadeHand hand) => Issued = hand;

    internal void Fired(ArcadeHand hand, double now)
    {
        if (hand == ArcadeHand.None) return;
        if (Issued == hand) Issued = ArcadeHand.None;
        if (hand == ArcadeHand.Left) _lastLeft = now; else _lastRight = now;
        _lastShot = now; _last = hand; _turn = Other(hand); _first = false;
    }

    internal void Refused(ArcadeHand hand)
    {
        if (Issued == hand) Issued = ArcadeHand.None;
        if (hand == ArcadeHand.Left) _leftOut = true; else if (hand == ArcadeHand.Right) _rightOut = true;
    }

    private bool Eligible(ArcadeHand hand, ArcadeGun left, ArcadeGun right, bool continuing)
    {
        if (hand == ArcadeHand.None || (hand == ArcadeHand.Left ? _leftOut : _rightOut)) return false;
        ArcadeGun gun = hand == ArcadeHand.Left ? left : right;
        return gun.Live && (!continuing || gun.Automatic);
    }

    private bool Due(ArcadeHand hand, double now, ArcadeGun left, ArcadeGun right, bool continuing)
    {
        ArcadeGun gun = hand == ArcadeHand.Left ? left : right;
        if (!gun.Ready || now < (hand == ArcadeHand.Left ? _lastLeft : _lastRight) + gun.Interval) return false;
        return !continuing || _last == hand || now >= _lastShot + gun.Interval / 2d;
    }

    private static ArcadeHand Other(ArcadeHand hand) => hand == ArcadeHand.Left ? ArcadeHand.Right : ArcadeHand.Left;
}

internal sealed class ArcadeTurnMemory
{
    private ArcadeHand _turn;
    private object? _main, _offhand;

    internal bool Holding => _turn != ArcadeHand.None;

    internal void Save(ArcadeHand turn, object main, object offhand) { _turn = turn; _main = main; _offhand = offhand; }

    internal ArcadeHand Take(object main, object offhand)
    {
        ArcadeHand turn = ReferenceEquals(main, _main) && ReferenceEquals(offhand, _offhand) ? _turn : ArcadeHand.None;
        Forget();
        return turn;
    }

    internal void Forget() { _turn = ArcadeHand.None; _main = _offhand = null; }
}
