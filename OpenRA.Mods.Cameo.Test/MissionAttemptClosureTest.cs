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

using System.Runtime.CompilerServices;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// MISSION-LIFECYCLE-01 (a): an attempt has one terminal. The tracker refuses a reopen of a closed attempt and a second
	// terminal, so the archive never carries two ends for one attempt. Attempt 0 (no attempt was committed) is never closed.
	[TestFixture]
	public class MissionAttemptClosureTest
	{
		static BotMissionAttemptTracker NewTracker()
		{
			var actor = (Actor)RuntimeHelpers.GetUninitializedObject(typeof(Actor));
			return new BotMissionAttemptTracker(actor, new BotMissionAttemptTrackerInfo());
		}

		static BotMissionRecord Attempt(string missionId, int attempt, BotMissionAttemptState state, string reason = null) =>
			new() { MissionId = missionId, Attempt = attempt, State = state, Reason = reason, Executor = "Squads" };

		[Test]
		public void ATerminalClosesTheAttemptSoALaterRecordIsRefused()
		{
			var tracker = NewTracker();
			Assert.That(tracker.Note(Attempt("raid:self:r1", 1, BotMissionAttemptState.Committed)), Is.True);
			Assert.That(tracker.Note(Attempt("raid:self:r1", 1, BotMissionAttemptState.Failed, BotMissionReasons.LostUnits)), Is.True);
			Assert.That(tracker.IsClosed("raid:self:r1", 1), Is.True);
			Assert.That(tracker.Note(Attempt("raid:self:r1", 1, BotMissionAttemptState.Progressing)), Is.False, "a reopen is refused");
		}

		[Test]
		public void ASecondTerminalIsRefusedAndTheFirstVerdictStands()
		{
			var tracker = NewTracker();
			Assert.That(tracker.Note(Attempt("raid:self:r1", 2, BotMissionAttemptState.Success, BotMissionReasons.Done)), Is.True);
			Assert.That(tracker.Note(Attempt("raid:self:r1", 2, BotMissionAttemptState.Released, BotMissionReasons.Superseded)), Is.False,
				"a second terminal is refused");
		}

		[Test]
		public void AttemptZeroCarriesNoIdentityAndIsNeverClosed()
		{
			var tracker = NewTracker();
			Assert.That(tracker.Note(Attempt("frans:77", 0, BotMissionAttemptState.Released, BotMissionReasons.Dropped)), Is.True);
			Assert.That(tracker.Note(Attempt("frans:77", 0, BotMissionAttemptState.Released, BotMissionReasons.TargetGone)), Is.True);
			Assert.That(tracker.IsClosed("frans:77", 0), Is.False);
		}

		[Test]
		public void AnEventIsAlwaysAcceptedAndAnotherAttemptIsNotAffected()
		{
			var tracker = NewTracker();
			tracker.Note(Attempt("raid:self:r1", 1, BotMissionAttemptState.Failed, BotMissionReasons.LostUnits));
			var reopened = new BotMissionRecord { MissionId = "raid:self:r1", Event = BotMissionEvent.Reopened };
			Assert.That(tracker.Note(reopened), Is.True, "a mission-level event is never an attempt transition");
			Assert.That(tracker.Note(Attempt("raid:self:r1", 2, BotMissionAttemptState.Committed)), Is.True, "the next attempt opens normally");
			Assert.That(tracker.NextAttemptNumber("raid:self:r1"), Is.EqualTo(3));
		}
	}
}
