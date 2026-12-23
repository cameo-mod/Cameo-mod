#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;
using System.IO;
using NUnit.Framework;

namespace OpenRA.Mods.Cameo.Test
{
	// WALL-TYPE-01 (USER: all walls count as buildings). The wall filter in GroundStatesCA must use the TargetableType token
	// that the rules write, "wall". The spelling "Wall" is not that token.
	[TestFixture]
	public sealed class WallTypeCaseTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void WallFilterUsesTheRulesSpelling()
		{
			var text = Source("mods/CA/Traits/BotModules/Squads/States/GroundStatesCA.cs");
			Assert.That(text.Contains("static readonly BitSet<TargetableType> WallTargetType = new(\"wall\");"), Is.True);
			Assert.That(text.Contains("new(\"Wall\")"), Is.False);
		}
	}
}
