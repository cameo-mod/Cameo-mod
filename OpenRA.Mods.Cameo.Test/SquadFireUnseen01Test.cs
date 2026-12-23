#region Copyright & License Information
/* Copyright OpenRA Developers and Contributors. See COPYING. */
#endregion

using System;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>SMART-B2 part 1: a group hit by a shooter it cannot see attacks the seen shot cell or steps out to a friend; it goes home only above the loss bar.</summary>
	[TestFixture]
	public sealed class SquadFireUnseen01Test
	{
		const string Bots = "mods/CA/Traits/BotModules/";
		static readonly CPos At = new(50, 50);

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static UnseenStep Choose(bool place = false, bool strong = false, bool friend = true, int loss = 0, bool marching = false, bool stopped = false) =>
			SquadFireUnseenCA.Choose(place, strong, friend, loss, 50, marching, stopped);

		[Test]
		public void AKnownPlaceIsAttackedOnlyWhenStrongEnough()
		{
			Assert.That(Choose(place: true, strong: true), Is.EqualTo(UnseenStep.Attack));
			Assert.That(Choose(place: true, strong: true, loss: 80), Is.EqualTo(UnseenStep.Attack), "still strong enough");
			Assert.That(Choose(place: true), Is.EqualTo(UnseenStep.Avoid));
		}

		[Test]
		public void HomeOnlyAboveTheLossBar()
		{
			Assert.That(Choose(loss: 50), Is.EqualTo(UnseenStep.Join), "at the bar it still steps out");
			Assert.That(Choose(loss: 51), Is.EqualTo(UnseenStep.Home));
			Assert.That(Choose(place: true, loss: 51), Is.EqualTo(UnseenStep.Home));
			Assert.That(Choose(friend: false), Is.EqualTo(UnseenStep.Home), "nobody to join: it never idles");
		}

		[Test]
		public void AMarchIsStoppedOnceAndNeverSentHomeForWantOfAFriend()
		{
			Assert.That(Choose(marching: true), Is.EqualTo(UnseenStep.Join));
			Assert.That(Choose(marching: true, friend: false), Is.EqualTo(UnseenStep.MarchOn));
			Assert.That(Choose(marching: true, stopped: true), Is.EqualTo(UnseenStep.MarchOn));
			Assert.That(Choose(place: true, strong: true, marching: true, stopped: true), Is.EqualTo(UnseenStep.MarchOn));
			Assert.That(Choose(marching: true, stopped: true, loss: 51), Is.EqualTo(UnseenStep.Home));
		}

		[Test]
		public void AGroupInTheFieldNeverMarchesOn()
		{
			foreach (var place in new[] { false, true })
				foreach (var strong in new[] { false, true })
					foreach (var friend in new[] { false, true })
						foreach (var loss in new[] { 0, 50, 51, 100 })
							Assert.That(Choose(place, strong, friend, loss), Is.Not.EqualTo(UnseenStep.MarchOn).And.Not.EqualTo(UnseenStep.None));
		}

		[Test]
		public void AUnitIsWorthItsHealth()
		{
			Assert.That(SquadFireUnseenCA.HealthValue(1000, 250, 1000), Is.EqualTo(250));
			Assert.That(SquadFireUnseenCA.HealthValue(1000, 1200, 1000), Is.EqualTo(1000), "never more than whole");
			Assert.That(SquadFireUnseenCA.HealthValue(1000, 5, 0), Is.EqualTo(1000), "no health to lose");
			Assert.That(SquadFireUnseenCA.HealthValue(1000, -5, 1000), Is.EqualTo(0));
			Assert.That(SquadFireUnseenCA.LossPercent(1750, 3000), Is.EqualTo(58));
			Assert.That(SquadFireUnseenCA.LossPercent(0, 0), Is.EqualTo(0));
		}

		[Test]
		public void NobodyFoundIsRememberedForOneCooldown()
		{
			Assert.That(SquadFireUnseenCA.LooksForFriend(false, 0, 50, -1, 1000, 150), Is.True, "the first hit");
			Assert.That(SquadFireUnseenCA.LooksForFriend(false, 0, 50, 1000, 1000, 150), Is.False, "the next hit in the same tick");
			Assert.That(SquadFireUnseenCA.LooksForFriend(false, 0, 50, 1000, 1149, 150), Is.False);
			Assert.That(SquadFireUnseenCA.LooksForFriend(false, 0, 50, 1000, 1150, 150), Is.True);
			Assert.That(SquadFireUnseenCA.LooksForFriend(true, 0, 50, -1, 1000, 150), Is.False, "a stopped march has no use for a friend");
			Assert.That(SquadFireUnseenCA.LooksForFriend(false, 51, 50, -1, 1000, 150), Is.False, "above the bar neither");
		}

		[Test]
		public void TheNearestFriendBeyondOneStepIsTaken()
		{
			var cells = new CPos[] { new(52, 50), new(50, 70), new(60, 50) };
			Assert.That(SquadFireUnseenCA.NearestBeyond(At, cells, 4), Is.EqualTo(new CPos(60, 50)), "the one 2 cells away is already there");
			Assert.That(SquadFireUnseenCA.NearestBeyond(At, cells, 1), Is.EqualTo(new CPos(52, 50)));
			Assert.That(SquadFireUnseenCA.NearestBeyond(At, cells, 20), Is.Null);
			Assert.That(SquadFireUnseenCA.NearestBeyond(At, [], 4), Is.Null);
		}

		[Test]
		public void TheStepEndsWhereItShould()
		{
			var place = new CPos(60, 50);
			Assert.That(SquadFireUnseenCA.Done(UnseenStep.Attack, At, place, 8, false), Is.False);
			Assert.That(SquadFireUnseenCA.Done(UnseenStep.Attack, new CPos(58, 50), place, 8, true), Is.True, "it looked at the shot cell");
			Assert.That(SquadFireUnseenCA.Done(UnseenStep.Attack, At, place, 8, true), Is.False, "a march attacks the place too");
			Assert.That(SquadFireUnseenCA.Done(UnseenStep.Avoid, At, place, 8, false), Is.True, "out of range");
			Assert.That(SquadFireUnseenCA.Done(UnseenStep.Avoid, At, place, 10, false), Is.False);
			Assert.That(SquadFireUnseenCA.Done(UnseenStep.Join, At, place, 4, false), Is.False);
			Assert.That(SquadFireUnseenCA.Done(UnseenStep.Join, new CPos(56, 50), place, 4, false), Is.True);
			Assert.That(SquadFireUnseenCA.Done(UnseenStep.Join, At, place, 4, true), Is.True, "one order out is enough on a march");
			Assert.That(SquadFireUnseenCA.Done(UnseenStep.Home, At, null, 4, false), Is.False);
			Assert.That(SquadFireUnseenCA.Done(UnseenStep.None, At, null, 0, false), Is.False, "switch off: a response ends as before");
		}

		[Test]
		public void TheWiring()
		{
			var fire = Source(Bots + "SquadManagerBotModuleCA.SquadFire.cs");
			Assert.That(fire, Does.Contain("var unseen = attacker == null && SquadFireUnseenOn;"));
			Assert.That(fire, Does.Contain("var march = unseen ? squad?.FuzzyStateMachine?.CurrentState as GroundUnitsAttackMoveStateCA : null;"), "off = a march is never interrupted");
			Assert.That(fire, Does.Contain("engage |= plan.Step == UnseenStep.Attack;"));
			Assert.That(fire, Does.Contain("FireOrder(bot, response, actor, \"AttackMove\", Target.FromCell(World, shot));"));
			Assert.That(fire, Does.Contain("response.March?.ForgetMarchOrders();"), "the march gives its orders again");
			Assert.That(fire, Does.Contain("dutyMap[id] = marched;"), "with the duty it had");

			var part = Source(Bots + "SquadManagerBotModuleCA.SquadFireUnseen.cs");
			Assert.That(part, Does.Contain("FireKnob(\"squad_fire.unseen_loss_pct\", Info.SquadFireUnseenLossPercent, 10, 90)"));
			Assert.That(part, Does.Not.Contain("shooter.Location").And.Not.Contain("shooter.CenterPosition").And.Not.Contain("shooter.IsDead"), "the hidden state of the shooter decides nothing");
			Assert.That(part, Does.Contain("memo.AloneTick = friend.HasValue ? -1 : now;"), "nobody found: no new search on the next hit");
			Assert.That(Regex.Matches(part, @"= UnseenFriend\(").Count, Is.EqualTo(1), "one place looks for a friend");
			Assert.That(part, Does.Contain("!TeamLeadKeepsGoing(squad) && !StalemateDefersRetreat(squad, \"fire_unseen_loss\")"), "the pushed blob and the breaker wave never flee");

			var log = fire[fire.IndexOf("void SquadFireLog(", StringComparison.Ordinal)..];
			Assert.That(log.IndexOf("#if CAMEO_DEV_LOGGING", StringComparison.Ordinal), Is.InRange(0, log.IndexOf("unseen.Shooter.IsDead", StringComparison.Ordinal)), "the cause is read in the DEV row only");

			Assert.That(Source(Bots + "SquadManagerBotModuleCA.RaidHarv.cs"), Does.Contain("WithUnseenPlaces(raidScoutTick >= 0"), "the scout is asked through the existing seam");
			Assert.That(AblationIds.SquadFireUnseen01, Is.EqualTo("squad_fire_unseen_01"));
			Assert.That(new SquadManagerBotModuleCAInfo().SquadFireUnseen, Is.False, "code default off");
			Assert.That(new SquadManagerBotModuleCAInfo().SquadFireUnseenLossPercent, Is.EqualTo(50));

			var ai = Source("packaging/ai.yaml");
			Assert.That(Regex.Matches(ai, @"\n\t\tSquadFireUnseen: true\n").Count, Is.EqualTo(6), "the six generic personalities");
			Assert.That(ai.IndexOf("\tSquadManagerBotModuleCA@classic:", StringComparison.Ordinal), Is.GreaterThan(ai.LastIndexOf("\t\tSquadFireUnseen: true", StringComparison.Ordinal)), "classic stays as it is");
		}
	}
}
