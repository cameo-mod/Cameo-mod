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
using System.IO;
using NUnit.Framework;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class McvYardLossDriveTest
	{
		[Test]
		public void DriveChecksDangerWithoutRetestingBuildingFootprint()
		{
			var path = Path.Combine(AppContext.BaseDirectory, "source/mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.McvYardLoss01.cs");
			var source = File.ReadAllText(path);
			var start = source.IndexOf("bool IBotMcvYardLossProvider.YardLossDestinationSafe", StringComparison.Ordinal);
			var end = source.IndexOf("McvYardLossSite IBotMcvYardLossProvider.FindYardLossSite", StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThanOrEqualTo(0));
			Assert.That(end, Is.GreaterThan(start));
			Assert.That(source[start..end], Does.Contain("YardCover(cell).Seen == 0")
				.And.Contain("requireClearEnd: reversePath.Count > 0 && reversePath[0] == cell")
				.And.Not.Contain("McvLadderCellOk").And.Not.Contain("CanDeployYardHere").And.Not.Contain("YardLossCellSafe"));
		}
	}
}
