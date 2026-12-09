using System;

namespace DualWieldLab;

internal sealed class ArcadeLowering
{
    internal enum Phase { Lowering, Held, Raising, Sinking, Sunk, Done }

    private readonly float _hold, _holstered, _framesPerSecond;

    internal ArcadeLowering(float holdFrame, float holsteredFrame, float framesPerSecond)
    {
        if (!(holsteredFrame >= 2f) || !(framesPerSecond > 0f) || float.IsInfinity(framesPerSecond))
            throw new ArgumentException("A holster curve with frames and a positive rate is required.");
        _holstered = holsteredFrame;
        _hold = Math.Max(1f, Math.Min(holsteredFrame - 1f, float.IsNaN(holdFrame) ? 1f : holdFrame));
        _framesPerSecond = framesPerSecond;
    }

    internal static ArcadeLowering Rising(float holdFrame, float holsteredFrame, float framesPerSecond)
        => new ArcadeLowering(holdFrame, holsteredFrame, framesPerSecond) { State = Phase.Raising, LeftFrame = holsteredFrame };

    internal Phase State { get; private set; } = Phase.Lowering;
    internal float HoldFrame => _hold;
    internal float LeftFrame { get; private set; }
    internal bool Sunk => State == Phase.Sunk;
    internal bool Done => State == Phase.Done;

    internal void Advance(float deltaTime)
    {
        if (!(deltaTime > 0f) || float.IsInfinity(deltaTime)) return;
        float step = deltaTime * _framesPerSecond;
        switch (State)
        {
            case Phase.Lowering:
                LeftFrame = Math.Min(_hold, LeftFrame + step);
                if (LeftFrame >= _hold) State = Phase.Held;
                break;
            case Phase.Raising:
                LeftFrame = Math.Max(0f, LeftFrame - step);
                if (LeftFrame <= 0f) State = Phase.Done;
                break;
            case Phase.Sinking:
                LeftFrame = Math.Min(_holstered, LeftFrame + step);
                if (LeftFrame >= _holstered) State = Phase.Sunk;
                break;
        }
    }

    internal bool Raise()
    {
        if (State != Phase.Lowering && State != Phase.Held && State != Phase.Sunk) return false;
        State = Phase.Raising;
        return true;
    }

    internal bool Sink()
    {
        if (State != Phase.Held) return false;
        State = Phase.Sinking;
        return true;
    }
}
