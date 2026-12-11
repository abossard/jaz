namespace Jaz;

internal sealed class CommandRouter(ConsoleApp app)
{
    public async ValueTask<bool> ExecuteAsync(
        string commandLine,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(commandLine);
        string[] parts = commandLine.Trim().Split(
            ' ',
            2,
            StringSplitOptions.RemoveEmptyEntries |
            StringSplitOptions.TrimEntries);
        string command = parts[0].ToLowerInvariant();
        string? argument = parts.Length == 2 ? parts[1] : null;
        switch (command)
        {
            case "/help":
                app.WriteHelp();
                return true;
            case "/backend":
                if (string.IsNullOrWhiteSpace(argument))
                {
                    app.Output.WriteLine(
                        $"Backend: {app.Options.Backend} (copilot, foundry, mock)");
                    return true;
                }

                await app.SwitchBackendAsync(argument, cancellationToken)
                    .ConfigureAwait(false);
                app.Output.WriteLine(
                    $"Backend: {app.Options.Backend} · model: {app.Options.EffectiveModel}");
                return true;
            case "/model":
                return await HandleModelAsync(argument, cancellationToken)
                    .ConfigureAwait(false);
            case "/endpoint":
                return await HandleEndpointAsync(argument, cancellationToken)
                    .ConfigureAwait(false);
            case "/login":
                return await HandleLoginAsync(argument, cancellationToken)
                    .ConfigureAwait(false);
            case "/logout":
                return HandleLogout(argument);
            case "/vars":
                app.WriteVars();
                return true;
            case "/steps":
                app.Output.WriteLine(app.Trace.RenderLastSteps());
                return true;
            case "/copy":
                return await HandleCopyAsync(argument, cancellationToken)
                    .ConfigureAwait(false);
            case "/clear":
                app.ClearConversation();
                app.Output.WriteLine("Conversation cleared.");
                return true;
            case "/load":
                return HandleLoad(argument);
            case "/sessions":
                WriteSessions();
                return true;
            case "/exit":
                app.RequestExit();
                return true;
            default:
                throw new CliUsageException($"Unknown command '{parts[0]}'. Use /help.");
        }
    }

    private async ValueTask<bool> HandleModelAsync(
        string? argument,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(argument))
        {
            if (app.Options.Backend.Equals("copilot", StringComparison.OrdinalIgnoreCase))
            {
                foreach (string model in await app.ListModelsAsync(cancellationToken)
                             .ConfigureAwait(false))
                {
                    app.Output.WriteLine(model);
                }

                return true;
            }

            app.Output.WriteLine($"Model: {app.Options.EffectiveModel}");
            return true;
        }

        await app.SwitchModelAsync(argument, cancellationToken).ConfigureAwait(false);
        app.Output.WriteLine($"Model: {app.Options.EffectiveModel}");
        return true;
    }

    private async ValueTask<bool> HandleEndpointAsync(
        string? argument,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(argument))
        {
            app.Output.WriteLine(
                app.Options.Endpoint?.ToString() ?? "No Foundry endpoint is configured.");
            return true;
        }

        if (!app.Options.Backend.Equals("foundry", StringComparison.OrdinalIgnoreCase))
        {
            throw new CliUsageException(
                "Use /backend foundry before setting a Foundry endpoint.");
        }

        Uri endpoint = OptionParser.ParseEndpoint(argument, "/endpoint");
        await app.SwitchEndpointAsync(endpoint, cancellationToken).ConfigureAwait(false);
        app.Output.WriteLine($"Endpoint: {endpoint}");
        return true;
    }

    private async ValueTask<bool> HandleLoginAsync(
        string? argument,
        CancellationToken cancellationToken)
    {
        string provider = string.IsNullOrWhiteSpace(argument)
            ? app.Options.Backend
            : argument.Trim().ToLowerInvariant();
        if (provider == "copilot")
        {
            await app.LoginCopilotAsync(cancellationToken).ConfigureAwait(false);
            app.Output.WriteLine("Copilot authentication is available.");
            return true;
        }

        if (provider != "foundry")
        {
            throw new CliUsageException("/login accepts copilot or foundry.");
        }

        app.Output.Write("Foundry API key: ");
        app.Output.Flush();
        string? key = await app.ReadSecretAsync(cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(key))
        {
            throw new CliUsageException("A Foundry API key is required.");
        }

        JazCredentials.Load()
            .With("foundry", "api_key", key.Trim())
            .Save();
        app.Output.WriteLine("Foundry API key saved.");
        return true;
    }

    private bool HandleLogout(string? argument)
    {
        string provider = string.IsNullOrWhiteSpace(argument)
            ? app.Options.Backend
            : argument.Trim().ToLowerInvariant();
        if (provider == "copilot")
        {
            app.Output.WriteLine(
                "Copilot sign-out is managed by the GitHub Copilot CLI.");
            return true;
        }

        if (provider != "foundry")
        {
            throw new CliUsageException("/logout accepts copilot or foundry.");
        }

        JazCredentials.Load()
            .Without("foundry", "api_key")
            .Save();
        app.Output.WriteLine("Foundry API key removed.");
        return true;
    }

    private async ValueTask<bool> HandleCopyAsync(
        string? argument,
        CancellationToken cancellationToken)
    {
        string text;
        int index = 1;
        if (string.IsNullOrWhiteSpace(argument) ||
            int.TryParse(argument, out index))
        {
            text = app.Trace.AnswerAt(index) ??
                   throw new CliUsageException($"Saved answer {index} does not exist.");
        }
        else if (argument.Equals("code", StringComparison.OrdinalIgnoreCase))
        {
            text = app.Trace.LastCode();
        }
        else if (argument.Equals("steps", StringComparison.OrdinalIgnoreCase))
        {
            text = app.Trace.RenderLastSteps();
        }
        else
        {
            throw new CliUsageException("/copy accepts n, code, or steps.");
        }

        if (string.IsNullOrEmpty(text))
        {
            throw new CliUsageException("There is nothing to copy.");
        }

        if (!await app.CopyAsync(text, cancellationToken).ConfigureAwait(false))
        {
            app.Output.WriteLine("Copy failed.");
            return true;
        }

        app.Output.WriteLine("Copied.");
        return true;
    }

    private bool HandleLoad(string? argument)
    {
        SessionReader reader = CreateReader();
        string? id = argument;
        if (string.IsNullOrWhiteSpace(id))
        {
            id = reader.List().FirstOrDefault()?.Id;
            if (id is null)
            {
                app.Output.WriteLine("No saved session is available.");
                return true;
            }
        }

        app.LoadSession(reader.ResolvePath(id!));
        return true;
    }

    private void WriteSessions()
    {
        IReadOnlyList<SessionSummary> sessions = CreateReader().List();
        if (sessions.Count == 0)
        {
            app.Output.WriteLine("No saved sessions.");
            return;
        }

        foreach (SessionSummary session in sessions)
        {
            string prompt = session.FirstPrompt ?? string.Empty;
            if (prompt.Length > 80)
            {
                prompt = prompt[..77] + "...";
            }

            app.Output.WriteLine(
                $"{session.Id} · {session.Started:yyyy-MM-dd HH:mm:ss zzz} · {prompt}");
        }
    }

    private SessionReader CreateReader() =>
        new(app.SessionLog.DirectoryPath ?? SessionLog.GetDefaultDirectory());
}
