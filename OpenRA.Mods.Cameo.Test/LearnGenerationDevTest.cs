// SPDX-License-Identifier: GPL-3.0-or-later
#if CAMEO_DEV_LOGGING
using System;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class LearnGenerationDevTest
	{
		[Test]
		public void SavedSelectionNeverFollowsCurrent()
		{
			var root = Directory.CreateTempSubdirectory();
			var policy = new string('a', 64);
			var id = "00000001_" + policy;
			var pin = string.Join(".", id, policy, policy, policy);
			var toggle = Path.Combine(root.FullName, "enabled.json");
			var parent = Path.Combine(root.FullName, "generations");
			var folder = Path.Combine(parent, id);
			var file = Path.Combine(folder, "learn_all.yaml");
			var fallback = new LearnLoadResult("missing", new LearnTable(), "");
			string Reason(string saved)
			{
				var choice = LearnGenerationDev.Select(root.FullName, true, saved, () => fallback, out var why);
				Assert.That(choice.Result.Table, Is.SameAs(fallback.Table));
				Assert.That(choice.Id, Is.Null);
				return why;
			}

			try
			{
				File.WriteAllText(toggle, "{\"version\":1,\"enabled\":true}");
				Assert.That(Reason(null), Is.EqualTo("save_pin_missing"));
				Assert.That(Reason("shipped"), Is.EqualTo("save_shipped"));
				Assert.That(Reason("../bad"), Is.EqualTo("save_pin"));
				Directory.CreateDirectory(parent);
				Assert.That(Reason(pin), Is.AnyOf("FileNotFoundException", "DirectoryNotFoundException"));
				Directory.CreateDirectory(folder);
				File.WriteAllText(file, "bad");
				Assert.That(Reason(pin), Is.EqualTo("snapshot_hash"));
			}
			finally
			{
				root.Delete(true);
			}
		}
	}
}
#endif
