// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

namespace Ft8Client.Rig.Find;

/// <summary>
/// What radios say when asked who they are, and the Hamlib model each answer means. From Hamlib 4.6.5 and 4.7.2:
/// rigs/yaesu/newcat.h (Yaesu "ID;" answers; the FTX-1's 0840 from 4.7), rigs/kenwood/kenwood.c (Kenwood "ID;"
/// answers), rigs/kenwood/elecraft.c (Elecraft "OM;"), rigs/icom/icom.c and the Icom model files (CI-V transceiver
/// IDs and default addresses), and include/hamlib/riglist.h (model numbers). See docs/08-open-questions.md.
/// </summary>
public static class RadioIds
{
    private static readonly Dictionary<int, (string Name, int Model)> YaesuIds = new()
    {
        [241] = ("FT-450", 1027), [244] = ("FT-450D", 1046), [310] = ("FT-950", 1028),
        // Hamlib's table says 135; Yaesu's FT-891 CAT manual is quoted as 0650. Both mean the FT-891.
        [135] = ("FT-891", 1036), [650] = ("FT-891", 1036),
        [570] = ("FT-991", 1035), [670] = ("FT-991A", 1035), [251] = ("FT-2000", 1029), [252] = ("FT-2000D", 1029),
        [583] = ("FTDX1200", 1034), [761] = ("FTDX10", 1042), [101] = ("FTDX9000D", 1030), [102] = ("FTDX9000 Contest", 1030),
        [103] = ("FTDX9000MP", 1030), [362] = ("FTDX5000", 1032), [460] = ("FTDX3000", 1037), [462] = ("FTDX3000DM", 1037),
        [681] = ("FTDX101D", 1040), [682] = ("FTDX101MP", 1044), [800] = ("FT-710", 1049),
        // Hamlib 4.7 and later only; every FTX-1 answers 0840, whichever head or amplifier it has.
        [840] = ("FTX-1", FtxOneModel),
    };

    private static readonly Dictionary<int, (string Name, int Model)> KenwoodIds = new()
    {
        [17] = ("TS-570D", 2004), [19] = ("TS-2000", 2014), [20] = ("TS-480", 2028), [21] = ("TS-590S", 2031),
        [22] = ("TS-990S", 2039), [23] = ("TS-590SG", 2037), [24] = ("TS-890S", 2041),
    };

    // Icom's transceiver ID is also the model's factory CI-V address.
    private static readonly Dictionary<int, (string Name, int Model)> IcomIds = new()
    {
        [0x94] = ("IC-7300", 3073), [0xA4] = ("IC-705", 3085), [0x98] = ("IC-7610", 3078), [0xA2] = ("IC-9700", 3081),
        [0x88] = ("IC-7100", 3070), [0x70] = ("IC-7000", 3060), [0x76] = ("IC-7200", 3061), [0x80] = ("IC-7410", 3067),
        [0x7C] = ("IC-9100", 3068), [0x7A] = ("IC-7600", 3063), [0x8E] = ("IC-7851", 3075), [0x74] = ("IC-7700", 3062),
        [0x6A] = ("IC-7800", 3056), [0x6E] = ("IC-756PROIII", 3057), [0x66] = ("IC-746PRO", 3046), [0x5E] = ("IC-718", 3013),
        [0x58] = ("IC-706MKIIG", 3011), [0xAC] = ("IC-905", 3090), [0xB2] = ("IC-7760", 3092),
    };

    /// <summary>Hamlib model number of the Yaesu FTX-1, first listed in Hamlib 4.7.</summary>
    public const int FtxOneModel = 1051;

    /// <summary>The CI-V addresses asked on each try: broadcast, then the factory addresses above.</summary>
    public static IReadOnlyList<int> IcomAddresses { get; } = [0x00, .. IcomIds.Keys];

    /// <summary>A Yaesu "ID;" answer (four digits), or null when unknown.</summary>
    public static (string Name, int Model)? Yaesu(int id) => YaesuIds.TryGetValue(id, out var r) ? r : null;

    /// <summary>A Kenwood "ID;" answer (three digits), or null when unknown. 17 is also every Elecraft.</summary>
    public static (string Name, int Model)? Kenwood(int id) => KenwoodIds.TryGetValue(id, out var r) ? r : null;

    /// <summary>An Icom transceiver ID, or null when unknown.</summary>
    public static (string Name, int Model)? Icom(int id) => IcomIds.TryGetValue(id, out var r) ? r : null;

    /// <summary>
    /// The Elecraft model from its "OM;" answer (options), as Hamlib's elecraft.c reads it: S and 4 for a K4, a 0 then 1
    /// or 2 at the model place for a KX2 or KX3, R for a K3S, else a K3.
    /// </summary>
    /// <param name="om">The answer, such as "OM AP-S----4---;".</param>
    public static (string Name, int Model) Elecraft(string om)
    {
        ArgumentNullException.ThrowIfNull(om);
        if (om.Contains('S') && om.Contains('4')) return ("K4", 2047);
        if (om.Length > 14 && om[13] == '0')
        {
            if (om[14] == '1') return ("KX2", 2044);
            if (om[14] == '2') return ("KX3", 2045);
        }
        return om.Contains('R') ? ("K3S", 2043) : ("K3", 2029);
    }

    /// <summary>The Elecraft K2's Hamlib model.</summary>
    public const int K2Model = 2021;
}
