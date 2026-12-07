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

namespace OpenRA.Mods.CA.Traits
{
	[Flags]
	public enum RefineryReason
	{
		None = 0,
		DockGain = 1,
		ShortenTrip = 2,
		Pressure = 4
	}

	/// <summary>One request per field group (addendum 04 C1). Demand only: no order, no lease, no payment.</summary>
	public readonly record struct NewRefineryRequest(int RequestId, int FieldGroup, int FieldIndex, RefineryReason Reasons);

	/// <summary>The inputs of the three demand signals for one field group (HARV_VALUE_02 section 4). Credits are longs.</summary>
	public readonly record struct DemandInput(
		long Wanted,
		long Committed,
		long NextCost,
		int PressureMilli,
		int RefineryPressureMilli,
		bool FieldHasStock,
		long SameFieldGain,
		long NewFieldGain,
		bool RefineryReserved,
		bool ExpansionReserved);

	public readonly record struct DemandSignals(long Headroom, bool Harvester, bool Refinery, bool Expansion);

	/// <summary>A flag that must hold (or clear) for a number of consecutive windows. Unknown input leaves it unchanged. The window counts are fixed anti-flap constants.</summary>
	public sealed class WindowHysteresis
	{
		readonly int windowsOn;
		readonly int windowsOff;
		int on;
		int off;

		public WindowHysteresis(int windowsOn, int windowsOff)
		{
			this.windowsOn = Math.Max(1, windowsOn);
			this.windowsOff = Math.Max(1, windowsOff);
		}

		public bool Active { get; private set; }

		/// <summary><paramref name="condition"/> null = unknown (state unchanged).</summary>
		public bool Observe(bool? condition)
		{
			if (condition == null)
				return Active;

			if (condition.Value)
			{
				off = 0;
				if (++on >= windowsOn)
					Active = true;
			}
			else
			{
				on = 0;
				if (++off >= windowsOff)
					Active = false;
			}

			return Active;
		}

		public void Reset()
		{
			on = off = 0;
			Active = false;
		}
	}

	/// <summary>
	/// HARV-VALUE-02 H1: the demand model of the harvester module. Pure. <c>wanted = norm x M/1000 x Ftravel/1000 x Fprod/1000</c>, a product with no cap
	/// (the norm is the learned <c>harv.value_per_refinery</c>, prior 4000; only an overflow guard bounds the result). Cash never enters <c>wanted</c>:
	/// it enters the starvation clock only. The signals rise together from the same pressure and census; none of them places an order.
	/// </summary>
	public static class HarvesterDemand
	{
		public const int ShortenWindows = 3;
		public const int ClearWindows = 2;
		public const int DockSaturationWindows = 3;

		/// <summary>Overflow guard for one per-mille factor (1000x). Not a demand limit.</summary>
		public const long FactorGuardMilli = 1_000_000;

		/// <summary>The wanted harvester value of one field group, in credits. Int128 inside, clamped to a long.</summary>
		public static long Wanted(long norm, int pressureMilli, long ftravelMilli, long fprodMilli)
		{
			if (norm <= 0 || pressureMilli <= 0 || ftravelMilli <= 0 || fprodMilli <= 0)
				return 0;

			// Overflow guard only (not a harvester cap): each factor is bounded to 1000x, and the product is divided step by step so it fits Int128.
			var v = (Int128)norm * Math.Min(pressureMilli, FactorGuardMilli) / 1000;
			v = v * Math.Min(ftravelMilli, FactorGuardMilli) / 1000;
			v = v * Math.Min(fprodMilli, FactorGuardMilli) / 1000;
			return v > long.MaxValue ? long.MaxValue : (long)v;
		}

		/// <summary>
		/// The travel factor in per mille: the observed cycle without dock wait over the learned reference (addendum 04 N3). Unknown cycle or reference = 1000.
		/// More harvesters on a saturated dock raise the wait, not this factor.
		/// </summary>
		public static long Ftravel(long cycleTicks, long waitTicks, long cycleRefTicks)
		{
			if (cycleTicks <= 0 || cycleRefTicks <= 0)
				return 1000;

			var travel = Math.Max(1, cycleTicks - Math.Max(0, waitTicks));
			var v = (Int128)travel * 1000 / cycleRefTicks;
			return v > int.MaxValue ? int.MaxValue : (long)v;
		}

		public static DemandSignals Signals(in DemandInput i)
		{
			var headroom = Math.Max(0, i.Wanted - i.Committed);
			var harvester = i.FieldHasStock && i.NextCost > 0 && headroom >= i.NextCost;
			var pressed = i.PressureMilli >= i.RefineryPressureMilli;
			var refinery = pressed && i.SameFieldGain > 0 && !i.RefineryReserved;
			var expansion = pressed && i.NewFieldGain > 0 && !i.ExpansionReserved;
			return new DemandSignals(headroom, harvester, refinery, expansion);
		}

		/// <summary>The reasons of the one refinery request of a group (addendum 04 C1). Empty = no request.</summary>
		public static RefineryReason Reasons(bool dockSaturated, bool shortenTrip, bool pressed, long sameFieldGain)
		{
			if (sameFieldGain <= 0)
				return RefineryReason.None;

			var r = RefineryReason.None;
			if (dockSaturated)
				r |= RefineryReason.DockGain;
			if (shortenTrip)
				r |= RefineryReason.ShortenTrip;
			if (pressed)
				r |= RefineryReason.Pressure;
			return r;
		}

		/// <summary>The zone-cap lift of the refinery law (addendum 04 C2): +1 for shortenTrip or dockGain, never for pressure alone.</summary>
		public static int ZoneCapLift(RefineryReason reasons) => (reasons & (RefineryReason.DockGain | RefineryReason.ShortenTrip)) != 0 ? 1 : 0;

		/// <summary>The shorten-trip test: the observed cycle is above the reference times the learned ratio (per mille). Unknown = null.</summary>
		public static bool? CycleTooLong(long cycleTicks, long cycleRefTicks, int shortenRatioMilli)
		{
			if (cycleTicks <= 0 || cycleRefTicks <= 0)
				return null;

			return cycleTicks * 1000 > cycleRefTicks * shortenRatioMilli;
		}
	}
}
