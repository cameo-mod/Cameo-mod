#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System.Collections.Generic;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// REF-SITE-PROTECT-01 (row ref_site_protect_01; USER 12-23, game cf165f74: "the power plant went exactly where the refinery should have been placed"). Pure.
	/// The reached fields that still wait for their refinery, each with what must stay free: its known legal refinery sites (a building may take some, never the last one),
	/// or, while no site list exists, the field's two gap rings. Filled by the planner from the flush-site owner; no map of its own and no copy of a cell set.
	/// </summary>
	public sealed class RefSiteProtectCA
	{
		/// <summary>How long the data is reused before the planner is asked again.</summary>
		public const int RefreshTicks = 25;

		/// <summary>A field with more legal sites than this has plenty: one building cannot take them all, so it is not listed (and no check runs over a long list).</summary>
		public const int MaxSites = 32;

		/// <summary>Placement orders remembered as taken ground until the flush owner has seen them (two planner replans).</summary>
		public const int IntentTicks = 500;
		public const int MaxIntents = 16;

		sealed class Field
		{
			public readonly List<CPos> Sites = new();
			public IReadOnlySet<CPos> Zone0;
			public IReadOnlySet<CPos> Zone1;
			public bool ByZone;
			public CVec BoxMin;
			public CVec BoxMax;
			public CPos Min;
			public CPos Max;
		}

		readonly List<Field> fields = new();
		readonly List<(CPos Min, CPos Max, int Tick)> intents = new();
		int used;

		public bool IsEmpty => used == 0;

		public int Fields => used;

		public int Sites { get; private set; }

		public int Intents => intents.Count;

		/// <summary>The checks answered since the last <see cref="Clear"/> (DEV cost row).</summary>
		public int Checks { get; private set; }

		/// <summary>Drops the fields. The remembered orders stay: they end by age.</summary>
		public void Clear()
		{
			used = 0;
			Sites = 0;
			Checks = 0;
		}

		Field Next()
		{
			if (used == fields.Count)
				fields.Add(new Field());

			var f = fields[used++];
			f.Sites.Clear();
			f.Zone0 = null;
			f.Zone1 = null;
			return f;
		}

		/// <summary>A field without a usable site list (the scan is pending, or its list is empty during a rescan): nothing may land on its two gap rings. The sets are the owner's, not copied.</summary>
		public void AddZone(IReadOnlySet<CPos> zone0, IReadOnlySet<CPos> zone1)
		{
			if (zone0 == null && zone1 == null)
				return;

			var f = Next();
			f.ByZone = true;
			f.Zone0 = zone0;
			f.Zone1 = zone1;
		}

		/// <summary>
		/// A field with known legal sites: the refinery's top-left cells and the bounding box of its footprint (offsets from the top-left).
		/// Returns false, and lists nothing, for an empty list (the caller falls back to the rings) and for more than <see cref="MaxSites"/> sites (plenty).
		/// </summary>
		public bool AddSites(IReadOnlyList<CPos> topLefts, CVec boxMin, CVec boxMax)
		{
			if (topLefts == null || topLefts.Count == 0 || topLefts.Count > MaxSites)
				return false;

			var f = Next();
			f.ByZone = false;
			f.BoxMin = boxMin;
			f.BoxMax = boxMax;
			var minX = int.MaxValue;
			var minY = int.MaxValue;
			var maxX = int.MinValue;
			var maxY = int.MinValue;
			foreach (var s in topLefts)
			{
				f.Sites.Add(s);
				minX = System.Math.Min(minX, s.X + boxMin.X);
				minY = System.Math.Min(minY, s.Y + boxMin.Y);
				maxX = System.Math.Max(maxX, s.X + boxMax.X);
				maxY = System.Math.Max(maxY, s.Y + boxMax.Y);
			}

			f.Min = new CPos(minX, minY);
			f.Max = new CPos(maxX, maxY);
			Sites += f.Sites.Count;
			return true;
		}

		/// <summary>A placement order was sent for a building whose tiles span min..max: its ground counts as taken for the next checks (two orders must not take the last two sites).</summary>
		public void NoteOrder(CPos min, CPos max, int now)
		{
			intents.RemoveAll(i => now - i.Tick >= IntentTicks);
			if (intents.Count >= MaxIntents)
				intents.RemoveAt(0);

			intents.Add((min, max, now));
		}

		/// <summary>
		/// True = a building on these tiles lands on a protected ring, or takes the last refinery site a waiting field still has. Sites already under a remembered order do
		/// not count as free; a field with no free site left before this building is not this building's doing and refuses nothing.
		/// </summary>
		public bool Blocks(IReadOnlyList<CPos> tiles, int now)
		{
			Checks++;
			for (var i = 0; i < used; i++)
			{
				var f = fields[i];
				if (f.ByZone)
				{
					foreach (var t in tiles)
						if ((f.Zone0 != null && f.Zone0.Contains(t)) || (f.Zone1 != null && f.Zone1.Contains(t)))
							return true;

					continue;
				}

				if (!AnyIn(tiles, f.Min, f.Max))
					continue;

				var freeBefore = 0;
				var freeAfter = 0;
				foreach (var s in f.Sites)
				{
					var min = new CPos(s.X + f.BoxMin.X, s.Y + f.BoxMin.Y);
					var max = new CPos(s.X + f.BoxMax.X, s.Y + f.BoxMax.Y);
					if (Ordered(min, max, now))
						continue;

					freeBefore++;
					if (!AnyIn(tiles, min, max))
					{
						freeAfter++;
						break;
					}
				}

				if (freeBefore > 0 && freeAfter == 0)
					return true;
			}

			return false;
		}

		static bool AnyIn(IReadOnlyList<CPos> tiles, CPos min, CPos max)
		{
			foreach (var t in tiles)
				if (t.X >= min.X && t.X <= max.X && t.Y >= min.Y && t.Y <= max.Y)
					return true;

			return false;
		}

		bool Ordered(CPos min, CPos max, int now)
		{
			foreach (var i in intents)
				if (now - i.Tick < IntentTicks && i.Min.X <= max.X && i.Max.X >= min.X && i.Min.Y <= max.Y && i.Max.Y >= min.Y)
					return true;

			return false;
		}
	}

	/// <summary>
	/// REF-SITE-PROTECT-01, the exit, per ready item (pure). No refusal is counted: an item whose complete whole-area search found no cell while fields are listed gets
	/// one waiver, runs unprotected for <see cref="WaiverTicks"/>, and the next search decides (it finds the protected cell and places there, or finds nothing and the
	/// item fails as it would have without this row). One waiver per item per <see cref="RegrantTicks"/>, so an item with no cell at all still reaches the failure path.
	/// The second way in: <see cref="StrikesToWaive"/> refusals of the same item at the issue point (the searches keep offering a cell the actual footprint may not take).
	/// </summary>
	public sealed class RefSiteWaivers<T>
	{
		public const int WaiverTicks = 250;
		public const int RegrantTicks = 3000;
		public const int StrikesToWaive = 3;
		public const int MaxItems = 32;

		readonly Dictionary<T, int> grants = new();
		readonly Dictionary<T, (int Count, int Tick)> strikes = new();
		readonly List<T> scratch = new();

		public int Count => grants.Count + strikes.Count;

		public bool Waived(T item, int now) => grants.TryGetValue(item, out var at) && now - at < WaiverTicks;

		/// <summary>True = the item gets its waiver now. False = it had one within <see cref="RegrantTicks"/>: the caller goes on to its failure path.</summary>
		public bool TryWaive(T item, int now)
		{
			if (grants.TryGetValue(item, out var at) && now - at < RegrantTicks)
				return false;

			scratch.Clear();
			foreach (var kv in grants)
				if (now - kv.Value >= RegrantTicks)
					scratch.Add(kv.Key);

			foreach (var gone in scratch)
				grants.Remove(gone);

			// Items that left their queue long ago are dropped above; this is the hard bound.
			if (grants.Count >= MaxItems)
				grants.Clear();

			grants[item] = now;
			strikes.Remove(item);
			return true;
		}

		/// <summary>One refusal of the item at the issue point. True from the <see cref="StrikesToWaive"/>th on.</summary>
		public bool Strike(T item, int now)
		{
			if (!strikes.TryGetValue(item, out var s) || now - s.Tick >= RegrantTicks)
			{
				if (strikes.Count >= MaxItems)
					strikes.Clear();

				s = default;
			}

			s = (s.Count + 1, now);
			strikes[item] = s;
			return s.Count >= StrikesToWaive;
		}
	}
}
