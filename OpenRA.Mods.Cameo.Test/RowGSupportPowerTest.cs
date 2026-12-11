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
using System.IO;
using NUnit.Framework;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>
	/// ROW-G part A (support powers): G-SP-1 adds the rows sp_slice and sp_quota (neutral) and corrects the owner line in the
	/// two design docs; G-SP-2 grants the sp-slice condition at trait enable, so the engine AS mounts are off before the first
	/// bot tick. Static source pins only.
	/// </summary>
	[TestFixture]
	public class RowGSupportPowerTest
	{
		const string SliceModule = "OpenRA.Mods.Cameo/Traits/BotModules/SupportPowerSliceBotModule.cs";

		static string RepoFile(string relative)
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;
			Assert.That(dir, Is.Not.Null, "repo root (mod.config) not found");
			return File.ReadAllText(Path.Combine(dir.FullName, relative));
		}

		[Test]
		public void TheSupportPowerRowsAreInThePlaceAndNeutral()
		{
			var rows = RepoFile("tools/ai/increment_switches.yaml");
			Assert.That(rows, Does.Contain("  sp_slice: neutral"), "class row sp_slice");
			Assert.That(rows, Does.Contain("  sp_quota: neutral"), "class row sp_quota");
			Assert.That(rows, Does.Contain("  sp_slice:                          # ROW-G G-SP-1."), "group row sp_slice");
			Assert.That(rows, Does.Contain("    SupportPowerSliceBotModule:\n      SliceEnabled: true\n"), "sp_slice arms SliceEnabled");
			Assert.That(rows, Does.Contain("  sp_quota:                          # ROW-G G-SP-1 (PERF-PLAYTEST-01)."), "group row sp_quota");
			Assert.That(rows, Does.Contain("    SupportPowerSliceBotModule:\n      WorkQuota: true\n"), "sp_quota arms WorkQuota");
		}

		[Test]
		public void TheSliceConditionIsGrantedAtEnableBetweenEnableAndDisable()
		{
			var source = RepoFile(SliceModule);
			var enable = source.IndexOf("protected override void TraitEnabled(Actor self)", StringComparison.Ordinal);
			var grant = source.IndexOf("ROW-G G-SP-2", StringComparison.Ordinal);
			var disable = source.IndexOf("protected override void TraitDisabled(Actor self)", StringComparison.Ordinal);
			Assert.That(enable, Is.GreaterThan(0));
			Assert.That(grant, Is.GreaterThan(enable), "the grant is inside TraitEnabled");
			Assert.That(disable, Is.GreaterThan(grant), "and before TraitDisabled");
			Assert.That(source.Substring(grant, disable - grant), Does.Contain("activeToken = self.GrantCondition(Info.ActiveCondition);"));
		}

		[Test]
		public void TheTickGrantStaysAsAFallback()
		{
			var source = RepoFile(SliceModule);
			Assert.That(source, Does.Contain("if (activeToken == Actor.InvalidConditionToken)\n\t\t\t\tactiveToken = self.GrantCondition(Info.ActiveCondition);"));
		}

		[Test]
		public void TheDesignDocsNameTheGenericOwner()
		{
			Assert.That(RepoFile("docs/design/AI_DATAFLOW.md"), Does.Contain("genericbot: SupportPowerSliceBotModule (owner, ROW-G G-SP-1)"));
			Assert.That(RepoFile("docs/design/AI_MASTER_PLAN.md"), Does.Contain("the owner line is corrected under ROW-G G-SP-1"));
		}
	}
}
