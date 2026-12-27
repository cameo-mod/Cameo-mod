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

using OpenRA.Mods.Common.Activities;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Traits
{
	// The supplies-depleted voice. Zero Hour's supply units (the Chinook, the Supply Truck, the Worker) say it when the source they were
	// emptying has run out and no other source is near (SupplyTruckAIUpdate.cpp 165-185, WorkerAIUpdate.cpp 1085-1100; the SuppliesDepletedVoice field of 19 Object lines, events
	// ChinookVoiceSuppliesDepleted, SupplyTruckVoiceSuppliesDepleted, WorkerVoiceSuppliesDepleted in Voice.ini). The engine's Harvester has HarvestVoice for the harvest order only. The harvest
	// activity (FindAndDeliverResources) already knows the moment: its LastSearchFailed turns true when no harvestable cell is in range. This trait watches the actor's current activity
	// for that edge, after the unit has harvested at least once since the last time, and plays the voice phrase. The pack has no
	// "next source is farther than a quarter of the scan distance" test, so the voice plays when the search finds nothing (the retail no-warehouse case).
	[Desc("Plays Voice (a phrase of the actor's voice set) once when a harvester that has harvested finds no more resources in range.")]
	public class GeneralsSuppliesDepletedVoiceInfo : ConditionalTraitInfo
	{
		[VoiceReference]
		[Desc("Voice phrase to play. A phrase the actor's voice set lacks plays nothing.")]
		public readonly string Voice = "SuppliesDepleted";

		public override object Create(ActorInitializer init) { return new GeneralsSuppliesDepletedVoice(this); }
	}

	public class GeneralsSuppliesDepletedVoice : ConditionalTrait<GeneralsSuppliesDepletedVoiceInfo>, INotifyHarvestAction, ITick
	{
		bool harvested;
		bool wasFailed;

		public GeneralsSuppliesDepletedVoice(GeneralsSuppliesDepletedVoiceInfo info)
			: base(info) { }

		// No engine object in this one, so a scratch test project can run it. Returns true when the voice should play now.
		public static bool Edge(bool harvestedSince, bool wasFailed, bool failed)
		{
			return harvestedSince && failed && !wasFailed;
		}

		void INotifyHarvestAction.Harvested(Actor self, string resourceType)
		{
			harvested = true;
		}

		void INotifyHarvestAction.MovingToResources(Actor self, CPos targetCell) { }

		void INotifyHarvestAction.MovementCancelled(Actor self) { }

		void ITick.Tick(Actor self)
		{
			if (IsTraitDisabled)
				return;

			var find = self.CurrentActivity as FindAndDeliverResources;
			var failed = find != null && find.LastSearchFailed;
			if (Edge(harvested, wasFailed, failed))
			{
				harvested = false;
				// retail plays this line for the owner only, and a tick runs on every machine
				if (GeneralsOwnerVoice.Hears(self.Owner, self.World.LocalPlayer) && self.HasVoice(Info.Voice))
					self.PlayVoice(Info.Voice);
			}

			wasFailed = failed;
		}
	}

	/// <summary>Who hears a unit line that only the unit's owner is meant to hear. It decides what plays on this machine and nothing else.</summary>
	public static class GeneralsOwnerVoice
	{
		/// <summary>True on the owner's own machine; false for every other player, a spectator and a replay viewer.</summary>
		public static bool Hears<T>(T owner, T local)
			where T : class
		{
			return local != null && ReferenceEquals(owner, local);
		}
	}
}
