from llm_context.providers.cli.base import CLIProvider


class CursorAgentCLIProvider(CLIProvider):
    @property
    def name(self) -> str:
        return "cursor-agent"

    @property
    def binary(self) -> str:
        return "cursor-agent"

    def build_command(self, context: str) -> list[str]:
        preamble = (
            "Use the following context for this session:\n\n"
            f"{context}\n\n"
            "Acknowledge that you have loaded this context, "
            "then wait for my instructions."
        )
        return [self.binary, preamble]
