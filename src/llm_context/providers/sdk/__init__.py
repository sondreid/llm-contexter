from llm_context.providers.anthropic import AnthropicProvider
from llm_context.providers.base import BaseProvider
from llm_context.providers.openai import OpenAIProvider

PROVIDERS: dict[str, type[BaseProvider]] = {
    "anthropic": AnthropicProvider,
}


def get_provider(name: str, api_key: str, model: str | None = None) -> BaseProvider:
    cls = PROVIDERS.get(name)
    if cls is None:
        raise ValueError(f"Unknown provider: {name}. Available: {list(PROVIDERS)}")
    return cls(api_key=api_key, model=model)
