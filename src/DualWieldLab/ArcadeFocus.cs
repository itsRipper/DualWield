using System;

namespace DualWieldLab;

internal sealed class ArcadeFocus
{
    internal const float FocusSeconds = .3f;
    internal const float DefaultSeparation = .10f, MinSeparation = .06f, MaxSeparation = .16f;
    internal const float MaxForward = .20f, MaxHeight = .12f;
    internal const float FocusSway = .6f;

    private float _progress;

    internal float Weight => _progress * _progress * (3f - 2f * _progress);

    internal void Update(bool wanted, float dt)
    {
        if (!(dt > 0f) || float.IsInfinity(dt)) return;
        _progress = Math.Max(0f, Math.Min(1f, _progress + (wanted ? dt : -dt) / FocusSeconds));
    }

    internal void Drop() => _progress = 0f;

    internal static float StanceWeight(bool arcade, float focus, float overlap)
        => arcade ? Clamp01(focus) * (1f - Clamp01(overlap)) : 0f;

    internal static float Clamp01(float value) => float.IsNaN(value) ? 0f : Math.Max(0f, Math.Min(1f, value));

    internal static float SwayScale(float weight) => 1f + (FocusSway - 1f) * Math.Max(0f, Math.Min(1f, weight));
}
