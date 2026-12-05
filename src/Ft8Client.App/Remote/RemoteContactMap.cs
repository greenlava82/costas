// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

namespace Ft8Client.App.Remote;

/// <summary>
/// Where the two ends of the contact are, for the phone's contact map. A point is null when its grid is not known;
/// nothing is guessed from the call sign.
/// </summary>
/// <param name="Me">My grid's centre as [lat, lon], or null with no grid set.</param>
/// <param name="Them">Their grid's centre as [lat, lon], or null until a grid is known.</param>
/// <param name="MyGrid">My grid as set, or blank.</param>
/// <param name="TheirGrid">Their grid as known, or blank.</param>
/// <param name="Distance">"8,412 mi", or blank without both points.</param>
/// <param name="ShortPath">Short-path bearing "47°", or blank.</param>
/// <param name="LongPath">Long-path bearing "227°", or blank.</param>
/// <param name="TheirTime">Their local time from QRZ, or blank.</param>
/// <param name="Sun">The subsolar point as [lat, lon], for the night shading.</param>
public sealed record RemoteContactMap(double[]? Me, double[]? Them, string MyGrid, string TheirGrid, string Distance,
                                      string ShortPath, string LongPath, string TheirTime, double[] Sun);
