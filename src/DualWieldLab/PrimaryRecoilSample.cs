using EFT.Animations;
using UnityEngine;

namespace DualWieldLab;

// The recoil EFT applied to the right weapon root this frame. A shot adds its impulse mid-frame (OnShot), after the
// root
// was posed, so values read later belong to the next frame; they are recorded right after ApplyComplexRotation.
internal static class PrimaryRecoilSample
{
    private static ProceduralWeaponAnimation? _source;
    private static Vector3 _rotation, _position;
    private static int _frame = -1;

    internal static void Record(ProceduralWeaponAnimation pwa)
    {
        if (!ReferenceEquals(pwa, _source)) return;
        var effect = pwa.Shootingg?.CurrentRecoilEffect;
        if (effect == null) { _frame = -1; return; }
        _rotation = effect.GetHandRotationRecoil();
        _position = effect.GetHandPositionRecoil();
        if (effect.WeaponRecoilEffect != null)
        {
            _rotation += effect.WeaponRecoilEffect.GetRotationRecoil();
            _position += effect.WeaponRecoilEffect.GetPositionRecoil();
        }
        float scale = pwa.Scale.y;
        if (scale < 1f && pwa.ShotNeedsFovAdjustments)
        {
            _rotation.x = Mathf.Atan(Mathf.Tan(_rotation.x * Mathf.Deg2Rad) * scale) * Mathf.Rad2Deg;
            _rotation.z = Mathf.Atan(Mathf.Tan(_rotation.z * Mathf.Deg2Rad) * scale) * Mathf.Rad2Deg;
        }
        _frame = Time.frameCount;
    }

    internal static bool IsCurrent(ProceduralWeaponAnimation pwa) => ReferenceEquals(pwa, _source) && _frame == Time.frameCount;

    internal static bool TryGet(ProceduralWeaponAnimation pwa, out Vector3 rotation, out Vector3 position)
    {
        rotation = _rotation; position = _position;
        if (!ReferenceEquals(pwa, _source)) { _source = pwa; _frame = -1; return false; }
        return _frame == Time.frameCount;
    }
}
