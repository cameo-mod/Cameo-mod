#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class EngineerWaitBusy01Test
	{
		[Test]
		public void WaitingDoesNotSpendTheEngineerAndExpiryCoolsOnlyThatTarget()
		{
			var source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", "mods/Cameo/Traits/BotModules/EngineerBotModule.cs"))
				.Replace("\r\n", "\n");
			Assert.That(source, Does.Contain("KeepBusyPlan(target, pass);\n\n\t\t\treturn false;"));
			Assert.That(source, Does.Not.Contain("busyPlan.Mover"));
			var cooldown = new SpyRetryMemo();
			cooldown.Refuse(19, 4500, 200, 1600, 3000);
			Assert.That(cooldown.Waiting(19, 4501), Is.True);
			Assert.That(cooldown.Waiting(20, 4501), Is.False);
			Assert.That(cooldown.Waiting(19, 4700), Is.False);
		}

		[Test]
		public void WaitingRetryCannotHandOffARefusedRouteOrOrderBeforeTheGate()
		{
			var source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", "mods/Cameo/Traits/BotModules/EngineerBotModule.cs"))
				.Replace("\r\n", "\n");
			var start = source.IndexOf("int PriorityAllCandidates(", StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThanOrEqualTo(0));
			var end = source.IndexOf("void RecordCapture(", start, StringComparison.Ordinal);
			Assert.That(end, Is.GreaterThan(start));
			var pass = source[start..end];
			var gate = pass.IndexOf("if (!TryRoute(", StringComparison.Ordinal);
			var refused = pass.IndexOf("LogBusyPlan(\"refused\", exposedAtGate", StringComparison.Ordinal);
			var accepted = pass.IndexOf("NoteRouteAccepted(target)", StringComparison.Ordinal);
			var drop = pass.IndexOf("if (busyRetry && TryBusyDrop(", StringComparison.Ordinal);
			Assert.That(gate, Is.GreaterThan(0));
			Assert.That(refused, Is.GreaterThan(gate));
			Assert.That(pass.IndexOf("return next;", refused, StringComparison.Ordinal),
				Is.InRange(refused, pass.IndexOf("if (TryHandoff(", StringComparison.Ordinal)));
			Assert.That(accepted, Is.GreaterThan(refused));
			Assert.That(drop, Is.GreaterThan(accepted));
			Assert.That(pass.IndexOf("var sent = Assign(", StringComparison.Ordinal), Is.GreaterThan(drop));
		}

		[TestCase(4499, true, 300, 30, true)]
		[TestCase(4500, true, 0, 60, false)]
		[TestCase(4501, true, 0, 60, false)]
		[TestCase(4499, false, 1, 60, false)]
		[TestCase(4499, true, -1, 60, false)]
		[TestCase(4499, true, 301, 60, false)]
		[TestCase(4499, true, 0, 29, false)]
		public void FreshContactAwayFromTheObjectiveBeforeTheDeadline(int now, bool contact, int age, int distance, bool expected)
		{
			var fact = new BotArmyBusyFact(default, 6000, 800, 300, now - age, age, contact);
			Assert.That(EngineerBusyRules.Ready(now, 4500, fact, new CPos(distance, 0), 300, 30), Is.EqualTo(expected));
		}
	}
}
