#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace OpenRA.Mods.Cameo.Test
{
	// NAXIS-ACADEMY-DELAY-01 (Orchestrator 12-23): the academy is what the first Naxis MCV needs, so its bot start delay is no longer than the MCV's own.
	[TestFixture]
	public sealed class NaxisAcademyDelay01Test
	{
		static readonly string Pack = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", "packs", "RedAlert2Mod", "Naxis", "yaml", "ai.yaml")).Replace("\r\n", "\n");

		// The value of a row inside the named dictionary of the pack (tabs: module 1, dictionary 2, row 3).
		static int Row(string dictionary, string name)
		{
			var start = Pack.IndexOf("\t\t" + dictionary + ":\n", StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThan(0), dictionary);
			var match = Regex.Match(Pack[start..], @"\A\t\t\w+:\n(?:\t\t\t.*\n)*?\t\t\t" + name + @": (\d+)\n");
			Assert.That(match.Success, Is.True, name);
			return int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
		}

		[Test]
		public void TheAcademyDoesNotStartLaterThanTheMcvItUnlocks()
		{
			Assert.That(Row("BuildingDelays", "naxis_academy"), Is.EqualTo(5000));
			Assert.That(Row("BuildingDelays", "naxis_academy"), Is.LessThanOrEqualTo(Row("UnitDelays", "naxis_naximobileconstructionvehicle")));
		}

		[Test]
		public void TheOtherNaxisDelaysStay()
		{
			Assert.That(Row("BuildingDelays", "naxis_radar"), Is.EqualTo(3000));
			Assert.That(Row("BuildingDelays", "naxis_techcenter"), Is.EqualTo(6000));
			Assert.That(Row("BuildingDelays", "naxis_naxirocketsilo"), Is.EqualTo(9000));
		}
	}
}
