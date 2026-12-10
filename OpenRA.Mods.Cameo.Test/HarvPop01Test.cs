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
using NUnit.Framework;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>
	/// HARV-POP-01: the idle-harvester loop checks searchedForResources before it pops. With the old pop-first order,
	/// the harvester that followed a successful search was popped and then dropped. The loop runs inside the bot tick
	/// with no world fixture here, so the wiring is source-pinned.
	/// </summary>
	[TestFixture]
	public class HarvPop01Test
	{
		const string RelPath = "OpenRA.Mods.CA/Traits/BotModules/HarvesterBotModuleCA.cs";

		static string Source()
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;

			Assert.That(dir, Is.Not.Null);
			return File.ReadAllText(Path.Combine(dir.FullName, RelPath)).Replace("\r\n", "\n");
		}

		[Test]
		public void TheLoopChecksTheFlagBeforePopping()
		{
			Assert.That(Source(), Does.Contain("while (!searchedForResources && harvestersNeedingOrders.TryPop(out var hno))"));
		}

		[Test]
		public void ThePopFirstOrderIsGone()
		{
			Assert.That(Source(), Does.Not.Contain("harvestersNeedingOrders.TryPop(out var hno) && !searchedForResources"));
		}
	}
}
