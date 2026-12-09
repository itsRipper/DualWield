using EFT;
using UnityEngine;

namespace DualWieldLab;

internal sealed class DualTransition
{
    private const float HandoverSeconds = .2f;
    private const float DrawTimeoutSeconds = 10f, HolsterTimeoutSeconds = 5f;
    private readonly PresentationFrameGate _drawReady = new PresentationFrameGate();
    private float _drawStartedAt, _holsterStartedAt;
    private float _handoverStartedAt = float.NegativeInfinity;

    internal bool DrawPending { get; private set; }
    internal bool Holstering { get; private set; }
    internal bool Active => DrawPending || Holstering;
    internal PlayerOwner? DrawOwner { get; private set; }
    internal bool DrawTimedOut => DrawPending && Time.unscaledTime - _drawStartedAt > DrawTimeoutSeconds;
    internal bool HolsterTimedOut => Holstering && Time.unscaledTime - _holsterStartedAt > HolsterTimeoutSeconds;
    internal float DrawSeconds => Time.unscaledTime - _drawStartedAt;

    internal void BeginPair(bool drawing, PlayerOwner? drawOwner)
    {
        DrawPending = drawing;
        DrawOwner = drawOwner;
        _drawStartedAt = Time.unscaledTime;
        _drawReady.Reset();
    }

    internal bool ObserveDrawReady(bool ready)
    {
        if (!ready) { _drawReady.Reset(); return false; }
        _drawReady.Mark(Time.frameCount);
        return _drawReady.Ready(Time.frameCount);
    }

    internal void CompleteDraw()
    {
        DrawPending = false;
        DrawOwner = null;
        _handoverStartedAt = float.NaN;
    }

    internal void BeginHolster()
    {
        Holstering = true;
        _holsterStartedAt = Time.unscaledTime;
    }

    internal void Reset()
    {
        DrawPending = Holstering = false;
        DrawOwner = null;
        _handoverStartedAt = float.NegativeInfinity;
    }

    // Stays 1 until the right hands settle in native idle (the operation can be Idling while the draw clip still blends
    // out).
    internal float MirrorPlacementWeight(OffhandVisualRig? rig)
    {
        if (Active) return 1f;
        if (float.IsNaN(_handoverStartedAt))
        {
            if (rig?.RightHandsIdle() != true) return 1f;
            _handoverStartedAt = Time.unscaledTime;
        }
        float t = (Time.unscaledTime - _handoverStartedAt) / HandoverSeconds;
        return t >= 1f ? 0f : 1f - Mathf.SmoothStep(0f, 1f, t);
    }
}
