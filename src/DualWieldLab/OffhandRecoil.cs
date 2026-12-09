using System;
using System.Reflection;
using EFT.Animations;
using EFT.Animations.NewRecoil;
using UnityEngine;

namespace DualWieldLab;

internal sealed class OffhandRecoil
{
    private static readonly Func<object, object> Clone = (Func<object, object>)Delegate.CreateDelegate(typeof(Func<object, object>),
        typeof(object).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic)!);

    private readonly NewRecoilShotEffect _effect;
    internal NewRecoilShotEffect Source { get; }

    private OffhandRecoil(NewRecoilShotEffect source, NewRecoilShotEffect effect) { Source = source; _effect = effect; }

    internal static OffhandRecoil? Create(ProceduralWeaponAnimation pwa)
    {
        if (pwa.Shootingg?.CurrentRecoilEffect is not NewRecoilShotEffect source
            || source.HandRotationRecoil == null || source.HandPositionRecoil == null || source.CameraRotationRecoil == null
            || source.ShotRecoilProcessValues == null) return null;
        var effect = (NewRecoilShotEffect)Clone(source);
        effect.HandRotationRecoil = (NewRotationRecoilProcess)Clone(source.HandRotationRecoil);
        effect.HandPositionRecoil = (RecoilProcessBase)Clone(source.HandPositionRecoil);
        effect.CameraRotationRecoil = (RecoilProcessBase)Clone(source.CameraRotationRecoil);
        effect.WeaponRecoil = new WeaponRecoil(source.WeaponRecoil != null && source.WeaponRecoil.Enable);
        if (source.WeaponRecoil?.Values != null) effect.WeaponRecoil.Initialize(source.WeaponRecoil.Values);
        else effect.WeaponRecoil.Values = Array.Empty<WeaponRecoilValue>();
        effect.ShotRecoilProcessValues = new ShotEffector.RecoilShotVal[source.ShotRecoilProcessValues.Length];
        for (int i = 0; i < effect.ShotRecoilProcessValues.Length; i++)
        {
            var value = (ShotEffector.RecoilShotVal)Clone(source.ShotRecoilProcessValues[i]);
            value.Initialize(effect);
            effect.ShotRecoilProcessValues[i] = value;
        }
        effect._firearmController = null;
        effect._autoFireOn = false;
        effect._autoFireShotIndex = 0;
        effect.UseOffset = false;
        Rest(effect.HandPositionRecoil);
        Rest(effect.CameraRotationRecoil);
        Rest(effect.HandRotationRecoil);
        effect.HandRotationRecoil.Reset();
        return new OffhandRecoil(source, effect);
    }

    private static void Rest(RecoilProcessBase process)
    {
        process.Current = process.Velocity = process.ForceAccumulatorLimitless = process.Offset = Vector3.zero;
        process.NeedUpdate = false;
        process.UseOffset = false;
    }

    internal void Fire(float force, bool automatic)
    {
        if (float.IsNaN(force) || float.IsInfinity(force) || force <= 0f) return;
        _effect._autoFireOn = automatic;
        _effect.HandRotationRecoil.SetAutoFireMode(automatic);
        _effect.AddRecoilForce(force);
    }

    internal void Step(float deltaTime, bool automatic)
    {
        _effect.RecoilEffectOn = Source.RecoilEffectOn;
        _effect.HandRotationRecoil.Intensity = Source.HandRotationRecoil.Intensity;
        _effect.HandPositionRecoil.Intensity = Source.HandPositionRecoil.Intensity;
        _effect.CameraRotationRecoil.Intensity = Source.CameraRotationRecoil.Intensity;
        _effect.SeparateIntensityFactors = Source.SeparateIntensityFactors;
        _effect._autoFireOn = automatic;
        _effect.HandRotationRecoil.SetAutoFireMode(automatic);
        _effect.FixedUpdate(deltaTime);
    }

    internal void Sample(ProceduralWeaponAnimation pwa, out Vector3 rotation, out Vector3 position)
    {
        rotation = _effect.GetHandRotationRecoil() + _effect.WeaponRecoil.GetRotationRecoil();
        position = _effect.GetHandPositionRecoil() + _effect.WeaponRecoil.GetPositionRecoil();
        float scale = pwa.Scale.y;
        if (scale < 1f && pwa.ShotNeedsFovAdjustments)
        {
            rotation.x = Mathf.Atan(Mathf.Tan(rotation.x * Mathf.Deg2Rad) * scale) * Mathf.Rad2Deg;
            rotation.z = Mathf.Atan(Mathf.Tan(rotation.z * Mathf.Deg2Rad) * scale) * Mathf.Rad2Deg;
        }
    }

    internal bool Quiet => _effect.HandRotationRecoil.Current.sqrMagnitude < .0025f && _effect.HandPositionRecoil.Current.sqrMagnitude < 1e-6f;
}
