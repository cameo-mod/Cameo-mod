// SPDX-License-Identifier: GPL-3.0-or-later
#if CAMEO_DEV_LOGGING
using System;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public class BluffShadowRow01Test
	{
		[TestCase(2, -1)]
		[TestCase(4, 1)]
		[TestCase(3, 0)]
		public void SideAgainstEastAxis(int y, int side)
		{
			Assert.That(SquadManagerBotModuleCA.BluffSide(new CPos(1, 3), new CPos(9, 3), new CPos(5, y)), Is.EqualTo(side));
		}

		[Test]
		public void MeasurementOnly()
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;

			Assert.That(dir, Is.Not.Null);
			var source = File.ReadAllText(Path.Combine(dir.FullName, "OpenRA.Mods.CA/Traits/BotModules/SquadManagerBotModuleCA.BluffShadow.cs"));
			Assert.That(DevBlockScan.ForbiddenCalls(source), Is.Empty);
		}
	}
}
#endif
