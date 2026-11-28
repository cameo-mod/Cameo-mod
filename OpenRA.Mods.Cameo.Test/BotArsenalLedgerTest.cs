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

using System.Linq;
using System.Text;
using System.Text.Json;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public class BotArsenalLedgerTest
	{
		static BotArsenalLedger Sample()
		{
			var ledger = new BotArsenalLedger();
			ledger.RecordCreated("tank");
			ledger.RecordCreated("tank");
			ledger.RecordCreated("rifle");
			ledger.RecordLost("tank", 800);
			ledger.RecordKill("tank", "rifle", 100);
			ledger.RecordKill("tank", "rifle", 100);
			ledger.RecordKill("tank", "apc", 600);
			ledger.RecordKill("rifle", "rifle", 100);
			return ledger;
		}

		[Test]
		public void BooksCreationLossAndKillsByVictim()
		{
			var tank = Sample().ByType["tank"];
			Assert.That(tank.Created, Is.EqualTo(2));
			Assert.That(tank.Lost, Is.EqualTo(1));
			Assert.That(tank.LostValue, Is.EqualTo(800));
			Assert.That(tank.KilledValue, Is.EqualTo(800));
			Assert.That(tank.KilledValueByVictim["rifle"], Is.EqualTo(200));
			Assert.That(tank.KilledValueByVictim["apc"], Is.EqualTo(600));
		}

		// Terra FIX 1 (ARMY-BRAIN S1): the live count per owner, as the statistics shadow books it with one token per actor.
		[Test]
		public void TheLiveCountFollowsDeathWithoutCountingItTwice()
		{
			var ledger = new BotArsenalLedger();
			var a = default(BotArsenalLedger.LiveToken);
			var b = default(BotArsenalLedger.LiveToken);
			a.Enter(ledger, "tank");
			a.Enter(ledger, "tank");
			b.Enter(ledger, "tank");
			Assert.That(ledger.ByType["tank"].Alive, Is.EqualTo(2), "one actor enters once");

			// Killed, then disposed: the second event does nothing.
			a.Leave(ledger, "tank");
			a.Leave(ledger, "tank");
			Assert.That(ledger.ByType["tank"].Alive, Is.EqualTo(1));
			Assert.That(ledger.ByType["tank"].Created, Is.EqualTo(0), "the match totals are booked apart");
			Assert.That(ledger.ByType["tank"].Lost, Is.EqualTo(0));
		}

		[Test]
		public void ACapturedActorMovesToTheNewOwner()
		{
			var old = new BotArsenalLedger();
			var taker = new BotArsenalLedger();
			var token = default(BotArsenalLedger.LiveToken);
			old.RecordCreated("tank");
			token.Enter(old, "tank");
			token.Move(old, taker, "tank");
			Assert.That(old.ByType["tank"].Alive, Is.EqualTo(0));
			Assert.That(taker.ByType["tank"].Alive, Is.EqualTo(1));
			Assert.That(old.ByType["tank"].Created, Is.EqualTo(1), "creation stays with the builder");
			Assert.That(taker.ByType["tank"].Created, Is.EqualTo(0));

			// It dies under the new owner: only that owner's count falls, and a late disposal changes nothing.
			token.Leave(taker, "tank");
			token.Leave(taker, "tank");
			token.Move(taker, old, "tank");
			Assert.That(taker.ByType["tank"].Alive, Is.EqualTo(0));
			Assert.That(old.ByType["tank"].Alive, Is.EqualTo(0), "a dead actor is not moved back in");
		}

		[Test]
		public void DisposalWithoutAKillLeavesTheLiveCountAndNotTheLosses()
		{
			var ledger = new BotArsenalLedger();
			var token = default(BotArsenalLedger.LiveToken);
			ledger.RecordCreated("mcv");
			token.Enter(ledger, "mcv");
			token.Leave(ledger, "mcv");
			Assert.That(ledger.ByType["mcv"].Alive, Is.EqualTo(0));
			Assert.That(ledger.ByType["mcv"].Lost, Is.EqualTo(0));
			Assert.That(ledger.ByType["mcv"].Created, Is.EqualTo(1));
		}

		[Test]
		public void APlayerWithoutALedgerIsNotBookedAndNeverGoesNegative()
		{
			var ledger = new BotArsenalLedger();
			var token = default(BotArsenalLedger.LiveToken);
			token.Enter(null, "tank");
			token.Move(null, ledger, "tank");
			Assert.That(ledger.ByType["tank"].Alive, Is.EqualTo(1));
			token.Move(ledger, null, "tank");
			token.Leave(null, "tank");
			Assert.That(ledger.ByType["tank"].Alive, Is.EqualTo(0));

			var stray = default(BotArsenalLedger.LiveToken);
			stray.Leave(ledger, "tank");
			Assert.That(ledger.ByType["tank"].Alive, Is.EqualTo(0));
		}

		[Test]
		public void TheShadowBooksEveryWayAnActorLeaves()
		{
			var path = System.IO.Path.Combine(System.AppContext.BaseDirectory, "source", "mods/Cameo/Traits/UpdatesPlayerStatistics.cs");
			var shadow = System.IO.File.ReadAllText(path);
			Assert.That(shadow, Does.Contain("live.Enter(ledger, type);"));
			Assert.That(shadow, Does.Contain("live.Move(LedgerOf(oldOwner), LedgerOf(newOwner), type);"));
			Assert.That(shadow.Split("live.Leave(LedgerOf(self.Owner), type);").Length - 1, Is.EqualTo(2), "the kill and the disposal");
		}

		[Test]
		public void OrderedPutsTheBiggestKillerFirst()
		{
			Assert.That(Sample().Ordered().Select(kv => kv.Key), Is.EqualTo(new[] { "tank", "rifle" }));
		}

		[TestCase(true)]
		[TestCase(false)]
		public void ArsenalRoundTripsAsJson(bool empty)
		{
			var b = new StringBuilder("{");
			AiMatchLogWriter.AppendArsenal(b, empty ? new BotArsenalLedger() : Sample(), true);
			b.Append('}');

			using var doc = JsonDocument.Parse(b.ToString());
			var arsenal = doc.RootElement.GetProperty("arsenal");
			Assert.That(arsenal.GetArrayLength(), Is.EqualTo(empty ? 0 : 2));
			if (!empty)
			{
				Assert.That(arsenal[0].GetProperty("type").GetString(), Is.EqualTo("tank"));
				Assert.That(arsenal[0].GetProperty("killed_by_victim").GetProperty("apc").GetInt32(), Is.EqualTo(600));
				Assert.That(arsenal[1].GetProperty("lost").GetInt32(), Is.Zero);
			}
		}
	}
}
