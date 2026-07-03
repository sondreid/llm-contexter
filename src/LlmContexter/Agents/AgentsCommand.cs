using System.ComponentModel;
using System.Diagnostics;
using LlmContexter.Agents.Runners;
using LlmContexter.Store;

namespace LlmContexter.Agents;

/// <summary>
/// `llm-contexter agents ...` — routed, tracked, killable model sessions.
/// A cheap starter model classifies the task (small/medium/large), the
/// matching tier model runs it headless, and every session lands in SQLite.
/// </summary>
public static class AgentsCommand
{
    private const string SessionEnv = "LLM_CONTEXTER_SESSION";
    private const string DepthEnv = "LLM_CONTEXTER_DEPTH";
    private const string RegistryEnv = "LLM_CONTEXTER_REGISTRY_SESSION";
    private static readonly string[] ValidTiers = { "small", "medium", "large" };

    public static int Run(string[] rest)
    {
        if (rest.Length == 0)
            throw new ContexterError("""
                usage: llm-contexter agents "<prompt>"   route and run a task
                       llm-contexter agents list|show <id>|resume <id>|kill <id>
                       llm-contexter agents spawn --tier small|medium|large "<task>"   (for models)
                """);

        return rest[0] switch
        {
            "list" => List(),
            "show" => Show(ParseId(rest.ElementAtOrDefault(1))),
            "resume" => Resume(ParseId(rest.ElementAtOrDefault(1))),
            "kill" => Kill(ParseId(rest.ElementAtOrDefault(1))),
            "spawn" => Spawn(rest[1..]),
            _ => RunTask(string.Join(' ', rest)),
        };
    }

    // ---- main flow: router -> base ----

    private static int RunTask(string prompt)
    {
        var config = AgentsConfig.LoadOrCreate();
        using var db = new AgentsDb();

        var tier = RouteTask(config, db, prompt);
        var modelRef = config.Tier(tier);
        Console.WriteLine($"[agents] tier: {tier} -> {modelRef.Tool}:{modelRef.Model}");

        var id = db.Insert(parentId: null, depth: 0, role: "base", tier, modelRef.Tool, modelRef.Model, prompt);
        var registryId = MirrorStart("agent-base", parent: null, modelRef);
        var result = Execute(db, id, modelRef, WithDelegationNote(prompt, depth: 1, config), systemPrompt: null,
            childDepth: 1, quiet: false, registryId);

        Console.WriteLine($"[agents] session {id} {(result.ExitCode == 0 ? "done" : $"failed (exit {result.ExitCode})")}"
            + (result.ToolSessionId is null ? "" : $" — resume with: llm-contexter agents resume {id}"));
        if (result.Denials > 0)
        {
            Console.WriteLine($"[agents] warning: {result.Denials} tool call(s) were denied — the task may be incomplete:");
            foreach (var denial in result.DenialDetails!)
                Console.WriteLine($"[agents]   denied {denial}");
            Console.WriteLine($"[agents] grant permissions via \"args\" in {Paths.AgentsConfigFile} (see docs/agents.md)");
        }
        return result.ExitCode;
    }

    private static string RouteTask(AgentsConfig config, AgentsDb db, string prompt)
    {
        var starter = config.Starter;
        var systemPrompt = AgentsConfig.LoadStarterPrompt();
        var id = db.Insert(parentId: null, depth: 0, role: "router", tier: null, starter.Tool, starter.Model, prompt);
        Console.WriteLine($"[agents] routing via {starter.Tool}:{starter.Model} ...");

        // The task is wrapped as data so the router classifies it instead of
        // obeying instructions inside it (e.g. "say exactly ...").
        var wrapped = $"Classify this task:\n<task>\n{prompt}\n</task>";
        try
        {
            var answer = AskRouter(starter, systemPrompt, wrapped, db, id);
            if (answer is null)
            {
                answer = AskRouter(starter, systemPrompt,
                    $"{wrapped}\n\nReply with exactly one word: small, medium, or large.", db, id);
            }
            if (answer is null)
            {
                db.Complete(id, "failed", null, null);
                throw new ContexterError("router did not answer small/medium/large — check the starter model "
                    + $"in {Paths.AgentsConfigFile} and the prompt in {Paths.StarterPromptFile}");
            }
            db.Complete(id, "done", 0, answer);
            return answer;
        }
        catch (ContexterError)
        {
            db.Complete(id, "failed", null, null);
            throw;
        }
    }

    private static string? AskRouter(ModelRef starter, string systemPrompt, string prompt, AgentsDb db, long id)
    {
        var run = AgentRunner.For(starter.Tool).Run(RunKind.Router, starter.Model, prompt, systemPrompt, starter.Args,
            new Dictionary<string, string>(), pid => db.SetPid(id, pid), quiet: true);
        var answer = run.FinalResult?.Trim().TrimEnd('.', '!').ToLowerInvariant();
        return ValidTiers.Contains(answer) ? answer : null;
    }

    // ---- spawn (called by models, not humans) ----

    private static int Spawn(string[] args)
    {
        string? tier = null;
        var promptParts = new List<string>();
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--tier" && i + 1 < args.Length)
                tier = args[++i];
            else
                promptParts.Add(args[i]);
        }
        var prompt = string.Join(' ', promptParts);
        if (tier is null || !ValidTiers.Contains(tier) || prompt.Length == 0)
            throw new ContexterError("usage: llm-contexter agents spawn --tier small|medium|large \"<task>\"");

        var parentVar = Environment.GetEnvironmentVariable(SessionEnv)
            ?? throw new ContexterError($"agents spawn is for delegation from a running session ({SessionEnv} is not set) — use: llm-contexter agents \"<prompt>\"");
        if (!long.TryParse(parentVar, out var parentId))
            throw new ContexterError($"invalid {SessionEnv} value '{parentVar}'");

        var depth = int.TryParse(Environment.GetEnvironmentVariable(DepthEnv), out var d) ? d : 1;
        var config = AgentsConfig.LoadOrCreate();
        if (depth > config.MaxDepth)
            throw new ContexterError($"delegation depth {depth} exceeds maxDepth {config.MaxDepth} — solve this subtask yourself");

        using var db = new AgentsDb();
        if (db.Get(parentId) is null)
            throw new ContexterError($"parent session {parentId} not found");

        var modelRef = config.Tier(tier);
        var id = db.Insert(parentId, depth, role: "sub", tier, modelRef.Tool, modelRef.Model, prompt);
        var registryId = MirrorStart("agent-sub", Environment.GetEnvironmentVariable(RegistryEnv), modelRef);
        Console.Error.WriteLine($"[agents] sub-session {id} ({tier} -> {modelRef.Tool}:{modelRef.Model})");

        var result = Execute(db, id, modelRef, WithDelegationNote(prompt, depth + 1, config), systemPrompt: null,
            childDepth: depth + 1, quiet: true, registryId);

        // stdout is the calling model's command output: result only.
        if (result.Denials > 0)
            Console.Error.WriteLine($"[agents] sub-session {id}: {result.Denials} tool call(s) denied");
        if (result.FinalResult is not null)
            Console.WriteLine(result.FinalResult);
        return result.ExitCode;
    }

    // ---- shared execution ----

    private static RunResult Execute(AgentsDb db, long id, ModelRef modelRef, string prompt,
        string? systemPrompt, int childDepth, bool quiet, string? registryId)
    {
        var env = new Dictionary<string, string>
        {
            [SessionEnv] = id.ToString(),
            [DepthEnv] = childDepth.ToString(),
        };
        if (registryId is not null)
        {
            env[RegistryEnv] = registryId;
        }

        try
        {
            var result = AgentRunner.For(modelRef.Tool).Run(RunKind.Task, modelRef.Model, prompt, systemPrompt,
                modelRef.Args, env, pid => db.SetPid(id, pid), quiet);
            if (result.ToolSessionId is not null)
                db.SetToolSessionId(id, result.ToolSessionId);
            // kill marks the row first, then kills the process; don't overwrite it.
            if (db.Get(id)?.Status == "killed")
            {
                MirrorComplete(registryId, "killed", result.ToolSessionId);
                return result;
            }
            var status = result.ExitCode == 0 ? "done" : "failed";
            db.Complete(id, status, result.ExitCode, result.FinalResult, result.DenialDetails);
            MirrorComplete(registryId, status, result.ToolSessionId);
            return result;
        }
        catch (ContexterError)
        {
            db.Complete(id, "failed", null, null);
            MirrorComplete(registryId, "failed", null);
            throw;
        }
    }

    /// <summary>
    /// Best-effort mirror of an agent run into the unified session registry
    /// (plain JSON, no SQLite) so it shows up in `sessions list`. The agents'
    /// own SQLite tree stays authoritative for agents mode.
    /// </summary>
    private static string? MirrorStart(string kind, string? parent, ModelRef modelRef)
    {
        try
        {
            var session = new Session(
                Id: SessionStore.NewId(),
                Tool: modelRef.Tool,
                NativeSessionId: null,
                Kind: kind,
                Parent: parent,
                Model: modelRef.Model,
                Cwd: Directory.GetCurrentDirectory(),
                Project: null,
                Status: "running",
                CreatedUtc: DateTime.UtcNow,
                EndedUtc: null,
                TranscriptPath: null);
            new SessionStore().Save(session);
            return session.Id;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static void MirrorComplete(string? registryId, string status, string? nativeSessionId)
    {
        if (registryId is null)
        {
            return;
        }
        try
        {
            var store = new SessionStore();
            if (store.Get(registryId) is { } session)
            {
                store.Save(session with
                {
                    Status = status,
                    NativeSessionId = nativeSessionId ?? session.NativeSessionId,
                    EndedUtc = DateTime.UtcNow,
                });
            }
        }
        catch (Exception)
        {
            // registry stays best-effort; the SQLite row already has the truth
        }
    }

    private static string WithDelegationNote(string prompt, int depth, AgentsConfig config)
    {
        if (depth > config.MaxDepth) return prompt;
        return prompt + "\n\n---\n" +
            "You may delegate self-contained subtasks to other models by running the shell command:\n" +
            $"  {SelfExe.Path} agents spawn --tier small|medium|large \"<subtask description>\"\n" +
            "This exact command is pre-approved — run it verbatim, do not ask for permission and do not " +
            "reconstruct it any other way (no `dotnet run`, no other binaries), or it will be denied. " +
            "It blocks until the sub-agent finishes and prints its result. " +
            "Use small for mechanical work, large only for genuinely hard subproblems.";
    }

    // ---- management ----

    private static int List()
    {
        using var db = new AgentsDb();
        db.MarkOrphans();
        var all = db.All();
        if (all.Count == 0)
        {
            Console.WriteLine("no agent sessions yet — start one with: llm-contexter agents \"<prompt>\"");
            return 0;
        }
        Console.WriteLine($"  {"id",-4} {"status",-8} {"role",-12} {"model",-32} {"created (utc)",-17} prompt");
        foreach (var s in all.Where(s => s.ParentId is null))
            PrintTree(s, all, indent: 0);
        return 0;
    }

    private static void PrintTree(AgentSession s, List<AgentSession> all, int indent)
    {
        var role = s.Tier is null ? s.Role : $"{s.Role}/{s.Tier}";
        var prompt = s.Prompt.ReplaceLineEndings(" ");
        if (prompt.Length > 60) prompt = prompt[..57] + "...";
        var status = s.Denials > 0 ? s.Status + "!" : s.Status;   // ! = had denied tool calls
        Console.WriteLine($"  {new string(' ', indent * 2)}{s.Id,-4} {status,-8} {role,-12} {s.Tool + ":" + s.Model,-32} {s.CreatedAt,-17} {prompt}");
        foreach (var child in all.Where(c => c.ParentId == s.Id))
            PrintTree(child, all, indent + 1);
    }

    private static int Show(long id)
    {
        using var db = new AgentsDb();
        db.MarkOrphans();
        var s = db.Get(id) ?? throw new ContexterError($"no session {id}");
        Console.WriteLine($"session:   {s.Id} ({s.Role}{(s.Tier is null ? "" : "/" + s.Tier)}, depth {s.Depth}{(s.ParentId is null ? "" : $", parent {s.ParentId}")})");
        Console.WriteLine($"status:    {s.Status}{(s.ExitCode is null ? "" : $" (exit {s.ExitCode})")}"
            + (s.Denials > 0 ? $" — {s.Denials} tool call(s) denied; task may be incomplete" : ""));
        foreach (var denial in s.DenialDetails)
            Console.WriteLine($"  denied:  {denial}");
        Console.WriteLine($"model:     {s.Tool}:{s.Model}");
        Console.WriteLine($"cwd:       {s.Cwd}");
        Console.WriteLine($"created:   {s.CreatedAt} utc{(s.EndedAt is null ? "" : $"   ended: {s.EndedAt} utc")}");
        if (s.Pid is not null) Console.WriteLine($"pid:       {s.Pid}");
        if (s.ToolSessionId is not null)
        {
            Console.WriteLine($"tool sid:  {s.ToolSessionId}");
            Console.WriteLine($"resume:    llm-contexter agents resume {s.Id}");
        }
        Console.WriteLine($"prompt:    {s.Prompt}");
        if (s.Result is not null) Console.WriteLine($"\n{s.Result}");
        return 0;
    }

    private static int Resume(long id)
    {
        using var db = new AgentsDb();
        var s = db.Get(id) ?? throw new ContexterError($"no session {id}");
        if (s.ToolSessionId is null)
            throw new ContexterError($"session {id} has no {s.Tool} session id recorded — it cannot be resumed");

        var argv = AgentRunner.For(s.Tool).ResumeCommand(s.ToolSessionId);
        Console.WriteLine($"[agents] resuming session {id}: {string.Join(' ', argv)}");
        var psi = new ProcessStartInfo(argv[0]) { UseShellExecute = false, WorkingDirectory = s.Cwd };
        foreach (var a in argv[1..])
            psi.ArgumentList.Add(a);
        Console.CancelKeyPress += (_, e) => e.Cancel = true;
        try
        {
            using var process = Process.Start(psi)
                ?? throw new ContexterError($"failed to start '{argv[0]}'");
            process.WaitForExit();
            return process.ExitCode;
        }
        catch (Win32Exception)
        {
            throw new ContexterError($"'{argv[0]}' not found on PATH");
        }
    }

    private static int Kill(long id)
    {
        using var db = new AgentsDb();
        var s = db.Get(id) ?? throw new ContexterError($"no session {id}");
        var targets = new List<AgentSession> { s };
        targets.AddRange(db.Descendants(id));

        var killed = 0;
        foreach (var target in targets)
        {
            if (target.Status != "running") continue;
            db.Complete(target.Id, "killed", null, target.Result);
            if (target.Pid is int pid && AgentsDb.ProcessAlive(pid))
            {
                try
                {
                    Process.GetProcessById(pid).Kill(entireProcessTree: true);
                    killed++;
                    Console.WriteLine($"[agents] killed session {target.Id} (pid {pid})");
                }
                catch (Exception e) when (e is ArgumentException or InvalidOperationException)
                {
                    // process exited between the check and the kill
                }
            }
        }
        if (killed == 0)
            Console.WriteLine($"[agents] session {id}: nothing running to kill");
        return 0;
    }

    private static long ParseId(string? raw) =>
        long.TryParse(raw, out var id)
            ? id
            : throw new ContexterError("expected a session id — see: llm-contexter agents list");
}
