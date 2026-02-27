from llm_context.models import Message
from llm_context.providers.base import BaseProvider


class AnthropicProvider(BaseProvider):
    @property
    def name(self) -> str:
        return "anthropic"

    @property
    def default_model(self) -> str:
        return "claude-sonnet-4-20250514"

    def complete(
        self, messages: list[Message], system_prompt: str = ""
    ) -> str:
        raise NotImplementedError("AnthropicProvider.complete() not yet implemented")
