using System;

namespace DualWieldLab;

internal sealed class CompatibilityRefusal : InvalidOperationException
{
    internal CompatibilityRefusal(string message) : base(message) { }
}
