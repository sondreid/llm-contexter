using System.Diagnostics;
using LlmContexter.Harnesses;
using LlmContexter.Store;

namespace LlmContexter.Agents;

/// <summary>
/// `llm-contexter agents ...` — routed, tracked, killable model sessions.
/// A cheap starter model classifies the task (small/medium/large), the
/// matching tier model runs it headless, and every session lands in SQLite.
/// </summary>
internal static class AgentsCommand
{
    /// <summary>The one place `agents` syntax is written: thrown on a usage error, and composed into the top-level help.</summary>
    internal const string Syntax =
        """
          agents "<prompt>"                       route to a small/medium/large model and run it
          agents list                             every agent session, as a tree
          agents show <id>                        one session's detail, including denied tool calls
          agents resume <id>                      reopen it interactively
          agents kill <id>                        kill it and its descendants
          agents spawn --tier small|medium|large "<task>"
                                                  delegation entrypoint, called by models
        """;

    private const string UsageText = "usage:\n" + Syntax;

    private const string SessionEnv = "LLM_CONTEXTER_SESSION";
    private const string DepthEnv = "LLM_CONTEXTER_DEPTH";
    private static readonly string[] ValidTiers = { "small", "medium", "large" };

    public static int Run(string[] rest)
    {
        if (rest.Length == 0)
        {
            throw new ContexterError(UsageText);
        }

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

    private static int RunTask(string prompt)
    {
        var config = AgentsConfig.LoadOrCreate();
        using var db = new AgentsDb();

        var tier = RouteTask(config, db, prompt);
        var modelRef = config.Tier(tier);
        Console.WriteLine($"[agents] tier: {tier} -> {modelRef.Harness}:{modelRef.Model}");

        var id = db.Insert(parentId: null, depth: 0, AgentRole.Base, tier, modelRef.Harness, modelRef.Model, prompt);
        var registryId = MirrorStart(SessionKind.AgentBase, parent: null, modelRef);
        var result = Execute(db, id, modelRef, WithDelegationNote(prompt, depth: 1, config), systemPrompt: null,
            childDepth: 1, quiet: false, registryId);

        Console.WriteLine($"[agents] session {id} {(result.ExitCode == 0 ? "done" : $"failed (exit {result.ExitCode})")}"
            + (result.HarnessSessionId is null ? "" : $" — resume with: llm-contexter agents resume {id}"));
        if (result.Denials > 0)
        {
            Console.WriteLine($"[agents] warning: {result.Denials} tool call(s) were denied — the task may be incomplete:");
            foreach (var denial in result.DenialDetails!)
            {
                Console.WriteLine($"[agents]   denied {denial}");
            }
            Console.WriteLine($"[agents] grant permissions via \"args\" in {Paths.AgentsConfigFile} (see docs/agents.md)");
        }
        return result.ExitCode;
    }

    /// <summary>
    /// Classifies the task into a tier with the starter model, as its own tracked
    /// session. The task travels wrapped in tags as data, so the router classifies
    /// it instead of obeying instructions inside it (e.g. "say exactly ...").
    /// </summary>
    private static string RouteTask(AgentsConfig config, AgentsDb db, string prompt)
    {
        var starter = config.Starter;
        var systemPrompt = AgentsConfig.LoadStarterPrompt();
        var id = db.Insert(parentId: null, depth: 0, AgentRole.Router, tier: null, starter.Harness, starter.Model, prompt);
        Console.WriteLine($"[agents] routing via {starter.Harness}:{starter.Model} ...");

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
                db.Complete(id, SessionStatus.Failed, null, null);
                throw new ContexterError("router did not answer small/medium/large — check the starter model "
                    + $"in {Paths.AgentsConfigFile} and the prompt in {Paths.StarterPromptFile}");
            }
            db.Complete(id, SessionStatus.Done, 0, answer);
            return answer;
        }
        catch (ContexterError)
        {
            db.Complete(id, SessionStatus.Failed, null, null);
            throw;
        }
    }

    private static string? AskRouter(ModelRef starter, string systemPrompt, string prompt, AgentsDb db, long id)
    {
        var run = Harness.Resolve(starter.Harness).RunHeadless(RunKind.Router, starter.Model, prompt, systemPrompt, starter.Args,
            new Dictionary<string, string>(), pid => db.SetPid(id, pid), quiet: true);
        var answer = run.FinalResult?.Trim().TrimEnd('.', '!').ToLowerInvariant();
        return ValidTiers.Contains(answer) ? answer : null;
    }

    /// <summary>
    /// Runs a subtask for a model that delegated to us. Only the final result goes
    /// to stdout, because stdout is the calling model's command output; progress
    /// and warnings go to stderr.
    /// </summary>
    private static int Spawn(string[] rest)
    {
        var args = Args.Parse(rest, UsageText, new[] { "--tier" }, Array.Empty<string>());
        var tier = args.Value("--tier");
        var prompt = string.Join(' ', args.Positionals);
        if (tier is null || !ValidTiers.Contains(tier) || prompt.Length == 0)
        {
            throw new ContexterError(UsageText);
        }

        var parentVar = Environment.GetEnvironmentVariable(SessionEnv)
            ?? throw new ContexterError($"agents spawn is for delegation from a running session ({SessionEnv} is not set) — use: llm-contexter agents \"<prompt>\"");
        if (!long.TryParse(parentVar, out var parentId))
        {
            throw new ContexterError($"invalid {SessionEnv} value '{parentVar}'");
        }

        var depth = int.TryParse(Environment.GetEnvironmentVariable(DepthEnv), out var d) ? d : 1;
        var config = AgentsConfig.LoadOrCreate();
        if (depth > config.MaxDepth)
        {
            throw new ContexterError($"delegation depth {depth} exceeds maxDepth {config.MaxDepth} — solve this subtask yourself");
        }

        using var db = new AgentsDb();
        if (db.Get(parentId) is null)
        {
            throw new ContexterError($"parent session {parentId} not found");
        }

        var modelRef = config.Tier(tier);
        var id = db.Insert(parentId, depth, AgentRole.Sub, tier, modelRef.Harness, modelRef.Model, prompt);
        var registryId = MirrorStart(SessionKind.AgentSub,
            Environment.GetEnvironmentVariable(SessionStore.RegistrySessionEnv), modelRef);
        Console.Error.WriteLine($"[agents] sub-session {id} ({tier} -> {modelRef.Harness}:{modelRef.Model})");

        var result = Execute(db, id, modelRef, WithDelegationNote(prompt, depth + 1, config), systemPrompt: null,
            childDepth: depth + 1, quiet: true, registryId);

        if (result.Denials > 0)
        {
            Console.Error.WriteLine($"[agents] sub-session {id}: {result.Denials} tool call(s) denied");
        }
        if (result.FinalResult is not null)
        {
            Console.WriteLine(result.FinalResult);
        }
        return result.ExitCode;
    }

    /// <summary>
    /// Runs one session's model to completion and records how it ended. A row
    /// already marked killed is left alone: kill marks the row before killing the
    /// process, so the dying wrapper must not overwrite that status.
    /// </summary>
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
            env[SessionStore.RegistrySessionEnv] = registryId;
        }

        try
        {
            var result = Harness.Resolve(modelRef.Harness).RunHeadless(RunKind.Task, modelRef.Model, prompt, systemPrompt,
                modelRef.Args, env, pid => db.SetPid(id, pid), quiet);
            if (result.HarnessSessionId is not null)
            {
                db.SetHarnessSessionId(id, result.HarnessSessionId);
            }
            if (db.Get(id)?.Status == SessionStatus.Killed)
            {
                MirrorComplete(registryId, SessionStatus.Killed, result.HarnessSessionId);
                return result;
            }
            var status = result.ExitCode == 0 ? SessionStatus.Done : SessionStatus.Failed;
            db.Complete(id, status, result.ExitCode, result.FinalResult, result.DenialDetails);
            MirrorComplete(registryId, status, result.HarnessSessionId);
            return result;
        }
        catch (ContexterError)
        {
            db.Complete(id, SessionStatus.Failed, null, null);
            MirrorComplete(registryId, SessionStatus.Failed, null);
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
                Harness: modelRef.Harness,
                NativeSessionId: null,
                Kind: kind,
                Parent: parent,
                Model: modelRef.Model,
                Cwd: Directory.GetCurrentDirectory(),
                Project: null,
                Status: SessionStatus.Running,
                Pid: Environment.ProcessId,
                CreatedUtc: DateTime.UtcNow,
                EndedUtc: null,
                TranscriptPath: null);
            SessionStore.Save(session);
            return session.Id;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Closes the mirrored registry record. Also best-effort: a failed write costs
    /// the mirror only, since the SQLite row already holds the outcome.
    /// </summary>
    private static void MirrorComplete(string? registryId, string status, string? nativeSessionId)
    {
        if (registryId is null)
        {
            return;
        }
        try
        {
            if (SessionStore.Get(registryId) is { } session)
            {
                SessionStore.Save(session with
                {
                    Status = status,
                    NativeSessionId = nativeSessionId ?? session.NativeSessionId,
                    Pid = null,
                    EndedUtc = DateTime.UtcNow,
                });
            }
        }
        catch (Exception)
        {
        }
    }

    private static string WithDelegationNote(string prompt, int depth, AgentsConfig config)
    {
        if (depth > config.MaxDepth)
        {
            return prompt;
        }
        return prompt + "\n\n---\n" +
            "You may delegate self-contained subtasks to other models by running the shell command:\n" +
            $"  {SelfExe.Path} agents spawn --tier small|medium|large \"<subtask description>\"\n" +
            "This exact command is pre-approved — run it verbatim, do not ask for permission and do not " +
            "reconstruct it any other way (no `dotnet run`, no other binaries), or it will be denied. " +
            "It blocks until the sub-agent finishes and prints its result. " +
            "Use small for mechanical work, large only for genuinely hard subproblems.";
    }

    private static int List()
    {
        using var db = new AgentsDb();
        db.FailOrphans();
        var all = db.All();
        if (all.Count == 0)
        {
            Console.WriteLine("no agent sessions yet — start one with: llm-contexter agents \"<prompt>\"");
            return 0;
        }
        Console.WriteLine($"  {"id",-4} {"status",-8} {"role",-12} {"model",-32} {"created (utc)",-17} prompt");
        foreach (var s in all.Where(s => s.ParentId is null))
        {
            PrintTree(s, all, indent: 0);
        }
        return 0;
    }

    /// <summary>One row per session, children indented under their parent. A '!' after the status marks denied tool calls.</summary>
    private static void PrintTree(AgentSession s, List<AgentSession> all, int indent)
    {
        var role = s.Tier is null ? s.Role : $"{s.Role}/{s.Tier}";
        var prompt = s.Prompt.ReplaceLineEndings(" ");
        if (prompt.Length > 60)
        {
            prompt = prompt[..57] + "...";
        }
        var status = s.Denials > 0 ? s.Status + "!" : s.Status;
        Console.WriteLine($"  {new string(' ', indent * 2)}{s.Id,-4} {status,-8} {role,-12} {s.Harness + ":" + s.Model,-32} {s.CreatedAt,-17} {prompt}");
        foreach (var child in all.Where(c => c.ParentId == s.Id))
        {
            PrintTree(child, all, indent + 1);
        }
    }

    private static int Show(long id)
    {
        using var db = new AgentsDb();
        db.FailOrphans();
        var s = db.Get(id) ?? throw new ContexterError($"no session {id}");
        Console.WriteLine($"session:   {s.Id} ({s.Role}{(s.Tier is null ? "" : "/" + s.Tier)}, depth {s.Depth}{(s.ParentId is null ? "" : $", parent {s.ParentId}")})");
        Console.WriteLine($"status:    {s.Status}{(s.ExitCode is null ? "" : $" (exit {s.ExitCode})")}"
            + (s.Denials > 0 ? $" — {s.Denials} tool call(s) denied; task may be incomplete" : ""));
        foreach (var denial in s.DenialDetails)
        {
            Console.WriteLine($"  denied:  {denial}");
        }
        Console.WriteLine($"model:     {s.Harness}:{s.Model}");
        Console.WriteLine($"cwd:       {s.Cwd}");
        Console.WriteLine($"created:   {s.CreatedAt} utc{(s.EndedAt is null ? "" : $"   ended: {s.EndedAt} utc")}");
        if (s.Pid is not null)
        {
            Console.WriteLine($"pid:       {s.Pid}");
        }
        if (s.HarnessSessionId is not null)
        {
            Console.WriteLine($"harness sid: {s.HarnessSessionId}");
            Console.WriteLine($"resume:    llm-contexter agents resume {s.Id}");
        }
        Console.WriteLine($"prompt:    {s.Prompt}");
        if (s.Result is not null)
        {
            Console.WriteLine($"\n{s.Result}");
        }
        return 0;
    }

    private static int Resume(long id)
    {
        using var db = new AgentsDb();
        var s = db.Get(id) ?? throw new ContexterError($"no session {id}");
        if (s.HarnessSessionId is null)
        {
            throw new ContexterError($"session {id} has no {s.Harness} session id recorded — it cannot be resumed");
        }

        var argv = Harness.Resolve(s.Harness).ResumeCommand(s.HarnessSessionId)
            ?? throw new ContexterError($"{s.Harness} cannot resume a session interactively");
        Console.WriteLine($"[agents] resuming session {id}: {string.Join(' ', argv)}");
        return ChildProcess.Run(argv, s.Cwd);
    }

    /// <summary>
    /// Marks the session and its descendants killed, then kills their processes.
    /// A process that exits between the liveness check and the kill is not an
    /// error — the row is already marked.
    /// </summary>
    private static int Kill(long id)
    {
        using var db = new AgentsDb();
        var s = db.Get(id) ?? throw new ContexterError($"no session {id}");
        var targets = new List<AgentSession> { s };
        targets.AddRange(db.Descendants(id));

        var killed = 0;
        foreach (var target in targets)
        {
            if (target.Status != SessionStatus.Running)
            {
                continue;
            }
            db.Complete(target.Id, SessionStatus.Killed, null, target.Result);
            if (target.Pid is int pid && ChildProcess.IsAlive(pid))
            {
                try
                {
                    Process.GetProcessById(pid).Kill(entireProcessTree: true);
                    killed++;
                    Console.WriteLine($"[agents] killed session {target.Id} (pid {pid})");
                }
                catch (Exception e) when (e is ArgumentException or InvalidOperationException)
                {
                }
            }
        }
        if (killed == 0)
        {
            Console.WriteLine($"[agents] session {id}: nothing running to kill");
        }
        return 0;
    }

    private static long ParseId(string? raw) =>
        long.TryParse(raw, out var id)
            ? id
            : throw new ContexterError("expected a session id — see: llm-contexter agents list");
}
