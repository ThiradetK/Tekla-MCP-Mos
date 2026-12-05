using System;
using System.Linq;
using System.IO;
using TeklaMcp.Core;
using TeklaMcp.Mcp;
using TeklaMcp.Tekla;
using TeklaMcp.Tools.Session;

namespace TeklaMcp
{
    internal static class Program
    {
        // No Tekla types may appear in this file: in the worker, the AssemblyResolver must be installed before any Tekla type loads.
        private static int Main(string[] args)
        {
            // 1. Protect the MCP channel. Keep the raw stdout stream for MCP; anything written via Console.Out
            //    (including Tekla API noise such as "Connection failed ...") goes to stderr instead.
            Stream stdout = Console.OpenStandardOutput();
            Stream stdin = Console.OpenStandardInput();
            Console.SetOut(Console.Error);

            var settings = Settings.Load();
            Log.Init(Console.Error);
            Log.MinLevel = settings.ParsedLogLevel();
            AppDomain.CurrentDomain.UnhandledException += (s, e) => Log.Error("Unhandled exception", e.ExceptionObject as Exception);

            if (args.Length == 1 && args[0] == "--worker")
            {
                Log.Tag = "worker";
                return WorkerHost.Run(stdin, stdout);
            }

            if (args.Length == 3 && args[0] == PdfImages.Switch) return PdfImages.ChildMain(args[1], args[2]);

            string exe = System.Diagnostics.Process.GetCurrentProcess().MainModule.FileName;
            if (args.Length > 0)
                return Registrar.Run(args, exe, new StreamWriter(stdout) { AutoFlush = true });

            Log.Info("TeklaMcp " + Protocol.ServerVersion + " starting. readOnly=" + settings.ReadOnly + " logDir=" + Log.Directory);

            // 2. Wire up. This process never loads Tekla; all Tekla calls go to the "--worker" child process.
            using (var tekla = new TeklaWorker(exe, TimeSpan.FromSeconds(settings.TeklaTimeoutSeconds)))
            {
                var registry = new ToolRegistry();
                registry.Add(new StatusTool(tekla, settings));
                foreach (var t in Tools.Query.QueryTools.Create(tekla)) registry.Add(t);
                foreach (var t in Tools.Data.DataTools.Create(tekla, settings)) registry.Add(t);
                var writeTools = Tools.Modify.WriteTools.Create(tekla, settings).ToList();
                foreach (var t in writeTools) registry.Add(t);
                var drawingTools = Tools.Drawing.DrawingTools.Create(tekla).ToList();
                var validationTools = Tools.Validation.ValidationTools.Create(tekla, settings).ToList();
                registry.Add(new Tools.Modify.BatchTool(Tools.Modify.WriteTools.BatchSteps(writeTools).Concat(Tools.Drawing.DrawingTools.BatchSteps(drawingTools)),
                    validationTools.OfType<IReadTool>().FirstOrDefault(t => t.Name == "tekla_clash_check")));
                foreach (var t in validationTools) registry.Add(t);
                foreach (var t in drawingTools) registry.Add(t);
                foreach (var t in Tools.Export.ExportTools.Create(tekla, settings)) registry.Add(t);

                var gate = new SafetyGate(settings,
                    new ConfirmTokenStore(TimeSpan.FromMinutes(settings.ConfirmTokenMinutes)),
                    new AuditLog(Log.Directory));

                return McpServer.ForStdio(stdin, stdout, registry, gate).Run();
            }
        }
    }
}


