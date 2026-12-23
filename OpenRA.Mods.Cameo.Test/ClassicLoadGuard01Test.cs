#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more information,
 * see COPYING.
 */
#endregion

using System;
using System.IO;
using NUnit.Framework;

namespace OpenRA.Mods.Cameo.Test
{
	// CLASSIC-LOAD-GUARD-01: a bot without genericbot (the classic reference bot) has a disabled planner at map load; WarmModelsAtLoad returns before the self field is read.
	[TestFixture]
	public sealed class ClassicLoadGuard01Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void WarmModelsAtLoadReturnsForADisabledPlannerBeforeAnyUseOfSelf()
		{
			var load = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.LoadModels.cs");
			var start = load.IndexOf("void WarmModelsAtLoad()", StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThanOrEqualTo(0));

			var body = load.Substring(start);
			var guard = body.IndexOf("\n\t\t\tif (IsTraitDisabled)\n\t\t\t\treturn;", StringComparison.Ordinal);
			var firstSelf = body.IndexOf("self.", StringComparison.Ordinal);
			Assert.That(guard, Is.GreaterThanOrEqualTo(0), "a disabled planner returns at once");
			Assert.That(firstSelf, Is.GreaterThan(guard), "the first use of the self field comes after the disabled-planner return");
			Assert.That(body, Does.Contain("\n\t\t\tif (!Info.PerfLoadModels || !player.IsBot || !Info.FieldCoverage || !Info.DriveRefineries || fields != null)\n\t\t\t\treturn;"));
		}
	}
}
