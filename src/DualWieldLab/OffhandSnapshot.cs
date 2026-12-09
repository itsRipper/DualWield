namespace DualWieldLab;

public enum OffhandAction : byte
{
    None = 0,
    Reload = 1,
    MagazineCheck = 2,
    ChamberCheck = 3,
    Examine = 4,
    FireModeCheck = 5,
    FireModeChange = 6,
    Malfunction = 7,
}

public struct OffhandSnapshot
{
    public string WeaponId;
    public bool Paired;
    public byte FireMode;
    public byte MalfunctionState;
    public string ChamberAmmo;
    public string MagazineId;
    public int MagazineCount;
    public float Durability;
    public OffhandAction Action;
    // Increases with every publication of the owner; a receiver ignores older ones of the same Session. A restarted
    // game starts a new Session.
    public int Sequence;
    public int Session;
}
