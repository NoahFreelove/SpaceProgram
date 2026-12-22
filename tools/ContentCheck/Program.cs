using System;
using System.IO;
using System.Linq;
using Game.Core.Campaigns;
using Game.Core.Content;

// Loads the base game plus every mod in the given folders and lists everything wrong with them.
if (args.FirstOrDefault(a => !Directory.Exists(a)) is { } missing) { Console.Error.WriteLine($"No such folder: {missing}"); return 2; }
var content = ContentDatabase.LoadDefault(args);
var problems = ContentValidation.Run(content);
foreach (var p in problems) Console.WriteLine($"[{p.PackId}] {p.Path}: {p.Message}");
Console.WriteLine($"{string.Join(", ", content.Packs.Select(p => p.Manifest.Id))}: {(problems.Count == 0 ? "no problems" : problems.Count + " problems")}");
return problems.Count == 0 ? 0 : 1;
