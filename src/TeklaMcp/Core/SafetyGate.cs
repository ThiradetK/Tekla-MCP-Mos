using System;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace TeklaMcp.Core
{
    /// <summary>
    /// Runs a tool according to its level.
    /// READ: run. WRITE/DESTRUCTIVE: refused in read-only mode; "preview" returns changes + confirm_token.
    /// Calls that delete (or all writes with confirmWrites) need "apply" with a token issued for the same tool and identical
    /// arguments; with mode omitted they return the preview. Other writes run in one call (preview checks, then apply).
    /// Every apply attempt is audited, and every refused call except an explicit mode="preview".
    /// </summary>
    internal sealed class SafetyGate
    {
        private readonly Settings _settings;
        private readonly ConfirmTokenStore _tokens;
        private readonly AuditLog _audit;

        public SafetyGate(Settings settings, ConfirmTokenStore tokens, AuditLog audit)
        {
            _settings = settings; _tokens = tokens; _audit = audit;
        }

        public ToolResult Run(ITool tool, JObject args)
        {
            args = args ?? new JObject();
            if (tool.Level == ToolLevel.Read) return ((IReadTool)tool).Execute(args);

            var wt = (IWriteTool)tool;
            string mode = (string)args[SchemaBuilder.ModeProperty];
            if (_settings.ReadOnly)
            {
                if (mode != "preview") Refused(wt, args, "read_only");
                return ToolResult.Fail("read_only", "Server is in read-only mode (settings.json readOnly=true). Write tools are disabled.");
            }

            if (mode == "preview") return Preview(wt, args);
            if (mode != null && mode != "apply")
            {
                Refused(wt, args, "invalid_mode");
                return ToolResult.Fail("invalid_mode", "Argument 'mode' must be \"preview\" or \"apply\".");
            }
            if (!string.IsNullOrEmpty((string)args[SchemaBuilder.TokenProperty])) return Apply(wt, args);
            if (!NeedsConfirm(wt, args)) return Direct(wt, args);
            return mode == null ? Audited(wt, args, () => Preview(wt, args)) : Apply(wt, args); // apply without token is refused there
        }

        /// <summary>A call refused before it reached Run (arguments do not match the schema): audited like other refusals.</summary>
        public void Rejected(ITool tool, JObject args, string reason)
        {
            if (tool is IWriteTool wt && (args?[SchemaBuilder.ModeProperty] as JValue)?.Value as string != "preview") Refused(wt, args, reason);
        }

        private void Refused(IWriteTool tool, JObject args, string reason) =>
            _audit.Write(tool.Name, tool.Level, "refused", args, null, reason);

        /// <summary>Preview step of a call that was meant to change something (mode is not "preview"): a refusal is audited.</summary>
        private ToolResult Audited(IWriteTool tool, JObject args, Func<ToolResult> preview)
        {
            ToolResult r;
            try { r = preview(); }
            catch (Exception ex)
            {
                Refused(tool, args, ex.GetType().Name + ": " + ex.Message);
                throw;
            }
            if (r.IsError) Refused(tool, args, (string)r.Data["error"]?["code"]);
            return r;
        }

        private bool NeedsConfirm(IWriteTool tool, JObject args) =>
            _settings.ConfirmWrites ||
            (tool.Level == ToolLevel.Destructive && (!(tool is IConditionalDestructive c) || c.Destroys(args)));

        /// <summary>One-call write: the preview still validates first, and its warnings are kept in the result.</summary>
        private ToolResult Direct(IWriteTool tool, JObject args)
        {
            var preview = Audited(tool, args, () => tool.Preview(args));
            if (preview.IsError) return preview;
            var result = Execute(tool, args);
            if (preview.Data["warnings"] is JArray warnings && warnings.Count > 0)
            {
                var all = result.Data["warnings"] as JArray ?? new JArray();
                foreach (var w in warnings)
                    if (!all.Any(x => JToken.DeepEquals(x, w))) all.Add(w.DeepClone());
                result.Data["warnings"] = all;
            }
            return result;
        }

        private ToolResult Preview(IWriteTool tool, JObject args)
        {
            if (!string.IsNullOrEmpty((string)args[SchemaBuilder.TokenProperty]))
                return ToolResult.Fail("unexpected_token", "Do not send confirm_token with mode \"preview\".");

            var result = tool.Preview(args);
            if (result.IsError) return result;

            if (tool.Level == ToolLevel.Destructive && !(result.Data["objects"] is JArray objs && objs.Count > 0))
                return ToolResult.Fail("preview_incomplete", "Internal error: destructive preview did not list the affected objects. Nothing was changed.");

            string token = _tokens.Issue(tool.Name, args, out DateTime expires);
            result.Data["confirm_token"] = token;
            result.Data["confirm_token_expires_utc"] = expires.ToString("o");
            result.Data["next_step"] = !NeedsConfirm(tool, args)
                ? "Dry run only. To make the change, call again without mode."
                : "Show these changes to the user. Only after the user explicitly approves, call " + tool.Name +
                                       " again with the same arguments, mode=\"apply\" and this confirm_token.";
            result.Summary = "PREVIEW ONLY - model not changed. " + result.Summary;
            return result;
        }

        private ToolResult Apply(IWriteTool tool, JObject args)
        {
            string token = (string)args[SchemaBuilder.TokenProperty];
            var check = _tokens.Consume(token, tool.Name, args);
            if (check != TokenCheck.Ok)
            {
                Refused(tool, args, "token_" + check.ToString().ToLowerInvariant());
                return ToolResult.Fail("confirm_token_" + Snake(check), TokenMessage(check));
            }
            return Execute(tool, args);
        }

        private ToolResult Execute(IWriteTool tool, JObject args)
        {
            ToolResult result;
            try { result = tool.Apply(args); }
            catch (Exception ex)
            {
                _audit.Write(tool.Name, tool.Level, "failed", args, null, ex.GetType().Name + ": " + ex.Message);
                throw;
            }
            _audit.Write(tool.Name, tool.Level, result.IsError ? "failed" : "applied", args, result.Data);
            return result;
        }

        private static string TokenMessage(TokenCheck c)
        {
            switch (c)
            {
                case TokenCheck.Missing: return "mode \"apply\" requires confirm_token. Call with mode \"preview\" first.";
                case TokenCheck.Unknown: return "confirm_token is unknown or already used. Run preview again.";
                case TokenCheck.Expired: return "confirm_token expired. Run preview again.";
                case TokenCheck.WrongTool: return "confirm_token was issued for a different tool. Run preview again.";
                case TokenCheck.ArgumentsChanged: return "Arguments differ from the preview. Run preview again with the final arguments.";
                default: return c.ToString();
            }
        }

        private static string Snake(TokenCheck c)
        {
            switch (c)
            {
                case TokenCheck.ArgumentsChanged: return "arguments_changed";
                case TokenCheck.WrongTool: return "wrong_tool";
                default: return c.ToString().ToLowerInvariant();
            }
        }
    }
}
