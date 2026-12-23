#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits;
using OpenRA.Mods.Cameo.Activities;
using OpenRA.Mods.Cameo.Warheads;
using OpenRA.Mods.Generals.Activities;
using OpenRA.Mods.Generals.Traits;
using OpenRA.Mods.Generals.Warheads;

namespace OpenRA.Mods.Generals.Test
{
	/// <summary>The origin of a factory-made vehicle moves so its drawn body sits on the exit's spawn point.</summary>
	[TestFixture]
	public sealed class SpawnFitTest
	{
		[Test]
		public void BodyAheadOfTheOriginMovesTheOriginBack()
		{
			SpawnFit.Shift(new SpawnFitInfo(), out var f0, out var r0);
			Assert.That((f0, r0), Is.EqualTo((0, 0)));
		}

		[TestCase(0, 0, 0)]
		[TestCase(35, 17, 0)]
		[TestCase(-359, 0, 0)]
		public void CentroidIsCancelled(int forward, int side, int expectedExtra)
		{
			var info = (SpawnFitInfo)new SpawnFitProbe(forward, side).Info;
			SpawnFit.Shift(info, out var f, out var r);
			Assert.That(f, Is.EqualTo(-forward - expectedExtra));
			Assert.That(r, Is.EqualTo(-side));
		}

		[Test]
		public void LongerBodiesSitDeeperByHalfTheDifference()
		{
			var info = (SpawnFitInfo)new SpawnFitProbe(0, 0, 1471, 927).Info;
			SpawnFit.Shift(info, out var f, out _);
			Assert.That(f, Is.EqualTo(-(1471 - 927) / 2));
		}

		[Test]
		public void ShorterBodiesAndNoReferenceAreNotMovedByLength()
		{
			SpawnFit.Shift((SpawnFitInfo)new SpawnFitProbe(0, 0, 800, 927).Info, out var a, out _);
			SpawnFit.Shift((SpawnFitInfo)new SpawnFitProbe(0, 0, 1471, -1).Info, out var b, out _);
			Assert.That((a, b), Is.EqualTo((0, 0)));
		}
	}

	/// <summary>Builds a SpawnFitInfo from yaml the way the rules do.</summary>
	sealed class SpawnFitProbe
	{
		public readonly object Info;

		public SpawnFitProbe(int forward, int side, int length = 0, int reference = -1)
		{
			var yaml = new MiniYaml("", new System.Collections.Generic.List<MiniYamlNode>
			{
				new("CentroidForward", forward.ToString()),
				new("CentroidSide", side.ToString()),
				new("Length", length.ToString()),
				new("ReferenceLength", reference.ToString()),
			});
			Info = LoadInfo(yaml);
		}

		static object LoadInfo(MiniYaml yaml)
		{
			var info = new SpawnFitInfo();
			FieldLoader.Load(info, yaml);
			return info;
		}
	}
}
