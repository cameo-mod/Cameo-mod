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

using System.Collections.Generic;
using System.Linq;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// SHARED-INDEX-02 slice 2: the one way a bot module reads the shared own-asset index (<see cref="IBotOwnAssets"/>).
	/// A module keeps one reader for its player and asks <see cref="OfOrNull"/>; null means "the index is not armed, keep your own walk".
	/// The index is looked up once, on the first read (the player's traits exist by then), so a module does not carry its own lookup pair.
	/// The rules of <see cref="IBotOwnAssets"/> still bind the caller: skip dead and out-of-world actors, check the owner, keep no list across ticks.
	/// </summary>
	public sealed class OwnAssetsReader
	{
		readonly Player player;
		IBotOwnAssets assets;
		bool resolved;

		public OwnAssetsReader(Player player)
		{
			this.player = player;
		}

		/// <summary>The index itself, or null when the player has none or it is not armed.</summary>
		public IBotOwnAssets ArmedOrNull
		{
			get
			{
				if (!resolved)
				{
					resolved = true;
					assets = player?.PlayerActor?.TraitsImplementing<IBotOwnAssets>().FirstOrDefault();
				}

				return assets != null && assets.Armed ? assets : null;
			}
		}

		/// <summary>The own actors of ONE class in actor-id order, or null when the index is not armed.</summary>
		public IReadOnlyList<Actor> OfOrNull(OwnAssetClass single)
		{
			return ArmedOrNull?.Of(single);
		}
	}
}
