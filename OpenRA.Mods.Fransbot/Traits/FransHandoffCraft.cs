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

using System;

namespace OpenRA.Mods.Common.Traits
{
	/// <summary>
	/// ENGINEER-HANDOFF-CRAFT-01 (row engineer_handoff_craft_01): the note "a craft is wanted for a capture hand-off" of the transport commander.
	/// One note per bot. It holds ids and numbers only, never a unit, and it ends by itself: craft lost, engineer or target gone, target owner
	/// changed, or time over. Pure and testable without a world; the module does the world reads and the lease calls.
	/// </summary>
	public sealed class FransHandoffCraft
	{
		/// <summary>The hard safety cap on both waits, in ticks (2 minutes). A configured or learned wait never passes it.</summary>
		public const int HardCapTicks = 3000;

		public bool Live { get; private set; }
		public uint Engineer { get; private set; }
		public uint Target { get; private set; }
		public int TargetOwner { get; private set; }
		public string Type { get; private set; }
		public uint Craft { get; private set; }
		public int Until { get; private set; }

		/// <summary>The tick the craft was asked for (the production request behind the note starts then).</summary>
		public int Asked { get; private set; }

		/// <summary>The id of the one craft this row caused to be built, 0 when none or when it is gone.</summary>
		public uint Built { get; private set; }

		/// <summary>The craft is asked for and not seen yet.</summary>
		public bool Waiting => Live && Craft == 0;

		/// <summary>The craft is kept for the next hand-off.</summary>
		public bool Holding => Live && Craft != 0;

		public static int Wait(int ticks) => Math.Clamp(ticks, 0, HardCapTicks);

		/// <summary>The pool the production cap is compared with when the row is on: only craft the commander can use, plus what is on order.</summary>
		public static int Pool(int usable, int pending) => Math.Max(0, usable) + Math.Max(0, pending);

		/// <summary>A waiting note whose production request (it lives requestTicks) is over.</summary>
		public bool RequestOver(int now, int requestTicks) => Waiting && now - Asked >= Math.Max(1, requestTicks);

		/// <summary>The request is over and no craft of the type is on order: the note waits for nothing and ends.</summary>
		public bool NothingOnOrder(int now, int requestTicks, int pending) => RequestOver(now, requestTicks) && pending <= 0;

		/// <summary>A refused run asked for production. False (and nothing changes) while another note lives: one kept craft per bot.</summary>
		public bool Want(uint engineer, uint target, int targetOwner, string type, int now, int buildTicks)
		{
			if (Live || type == null || engineer == 0 || target == 0)
				return false;

			Live = true;
			Engineer = engineer;
			Target = target;
			TargetOwner = targetOwner;
			Type = type;
			Craft = 0;
			Until = now + Wait(buildTicks);
			Asked = now;
			return true;
		}

		/// <summary>The craft entered the world and its lease was taken. The time now runs for the hand-off to pick it up.</summary>
		public bool Got(uint craft, int now, int keepTicks)
		{
			if (!Waiting || craft == 0)
				return false;

			Craft = craft;
			Built = craft;
			Until = now + Wait(keepTicks);
			return true;
		}

		/// <summary>Why the note ends now, or null while it stays. The order is fixed so the DEV row names one reason.</summary>
		public string Ended(int now, bool engineerGone, bool targetGone, bool ownerChanged, bool craftGone) =>
			!Live ? null
			: Holding && craftGone ? "craft_lost"
			: engineerGone ? "engineer_gone"
			: targetGone ? "target_gone"
			: ownerChanged ? "owner_changed"
			: now >= Until ? "time_over"
			: null;

		public void End()
		{
			Live = false;
			Engineer = 0;
			Target = 0;
			TargetOwner = -1;
			Type = null;
			Craft = 0;
			Until = 0;
			Asked = 0;
		}

		public void BuiltGone() => Built = 0;
	}
}
