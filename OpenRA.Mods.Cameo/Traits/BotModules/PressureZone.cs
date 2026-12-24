#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;
using System.Collections.Generic;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>
	/// MASTERAI-COST-01: "is any of these cells within radius cells of this one", with CVec.Length's rounding down (Length &lt;= r is the same as
	/// LengthSquared &lt; (r + 1) * (r + 1)). A cell outside the box around all centres, widened by the radius, is answered without a distance.
	/// </summary>
	public readonly struct PressureZone
	{
		readonly IReadOnlyList<CPos> centres;
		readonly int radius;
		readonly long limit;
		readonly int minX;
		readonly int minY;
		readonly int maxX;
		readonly int maxY;

		public PressureZone(IReadOnlyList<CPos> centres, int radius)
		{
			this.centres = centres;
			this.radius = radius;
			limit = radius < 0 ? 0 : (long)(radius + 1) * (radius + 1);
			minX = minY = int.MaxValue;
			maxX = maxY = int.MinValue;
			foreach (var centre in centres)
			{
				minX = Math.Min(minX, centre.X);
				minY = Math.Min(minY, centre.Y);
				maxX = Math.Max(maxX, centre.X);
				maxY = Math.Max(maxY, centre.Y);
			}
		}

		public bool Contains(CPos cell)
		{
			if (centres.Count == 0 || cell.X < minX - radius || cell.X > maxX + radius || cell.Y < minY - radius || cell.Y > maxY + radius)
				return false;

			for (var i = 0; i < centres.Count; i++)
				if ((cell - centres[i]).LengthSquared < limit)
					return true;

			return false;
		}
	}
}
