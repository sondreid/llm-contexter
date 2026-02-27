from llm_context.providers.cli.base import CLIProvider


class CodexCLIProvider(CLIProvider):
    @property
    def name(self) -> str:
        return "codex"

    @property
    def binary(self) -> str:
        return "codex"

    def build_command(self, context: str) -> list[str]:
        return [self.binary, "-c", f"developer_instructions={context}"]
