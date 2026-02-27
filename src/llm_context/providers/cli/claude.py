from llm_context.providers.cli.base import CLIProvider


class ClaudeCLIProvider(CLIProvider):
    @property
    def name(self) -> str:
        return "claude"

    @property
    def binary(self) -> str:
        return "claude"

    def build_command(self, context: str) -> list[str]:
        return [self.binary, "--append-system-prompt", context]
