using System.Collections.Generic;
using EFT;
using EFT.InventoryLogic;
using EFT.Settings;
using EFT.Settings.Game;

namespace DualWieldLab;

internal sealed class TacticalDevices
{
    private readonly List<LightComponent> _components = new List<LightComponent>(4);
    private TacticalDevice[] _devices = new TacticalDevice[4];

    internal static bool PressMode =>
        (GameSettingsGroup.ETacticalInputMode)Comfort.Common.Singleton<SettingsManager>.Instance.Game.Settings.TacticalInputMode
        == GameSettingsGroup.ETacticalInputMode.Press;

    internal static bool AnyActive(Weapon weapon)
    {
        foreach (Slot slot in weapon.AllSlots)
            if (slot.ContainedItem?.GetItemComponent<LightComponent>() is LightComponent light && light.IsActive) return true;
        return false;
    }

    internal bool TryCompute(Weapon weapon, TacticalAction action, bool pressMode, out LightsState[] states)
    {
        Collect(weapon);
        states = System.Array.Empty<LightsState>();
        int count = _components.Count;
        if (count == 0) return false;
        for (int i = 0; i < count; i++)
            _devices[i] = new TacticalDevice { Active = _components[i].IsActive, Mode = _components[i].SelectedMode, ModesCount = _components[i]._template.ModesCount };
        if (!TacticalSync.Apply(action, pressMode, _devices, count)) return false;
        states = new LightsState[count];
        for (int i = 0; i < count; i++)
            states[i] = new LightsState { Id = _components[i].Item.Id, IsActive = _devices[i].Active, LightMode = _devices[i].Mode };
        return true;
    }

    internal bool HasDevices(Weapon weapon)
    {
        foreach (Slot slot in weapon.AllSlots)
            if (slot.ContainedItem?.GetItemComponent<LightComponent>() != null) return true;
        return false;
    }

    private void Collect(Weapon weapon)
    {
        _components.Clear();
        foreach (Slot slot in weapon.AllSlots)
            if (slot.ContainedItem?.GetItemComponent<LightComponent>() is LightComponent light) _components.Add(light);
        if (_devices.Length < _components.Count) _devices = new TacticalDevice[_components.Count];
    }
}
