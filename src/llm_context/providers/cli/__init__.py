from llm_context.providers.cli.base import CLIProvider
from llm_context.providers.cli.claude import ClaudeCLIProvider
from llm_context.providers.cli.codex import CodexCLIProvider
from llm_context.providers.cli.cursor_agent import CursorAgentCLIProvider

CLI_PROVIDERS: dict[str, type[CLIProvider]] = {
    "claude": ClaudeCLIProvider,
    "codex": CodexCLIProvider,
    "cursor-agent": CursorAgentCLIProvider,
}


def get_cli_provider(name: str) -> CLIProvider:
    cls = CLI_PROVIDERS.get(name)
    if cls is None:
        available = ", ".join(CLI_PROVIDERS)
        raise ValueError(f"Unknown CLI provider: {name}. Available: {available}")
    return cls()
