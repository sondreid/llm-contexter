from abc import ABC, abstractmethod

from llm_context.models import Message


class BaseProvider(ABC):
    def __init__(self, api_key: str, model: str | None = None) -> None:
        self.api_key = api_key
        self.model = model or self.default_model

    @property
    @abstractmethod
    def name(self) -> str: ...

    @property
    @abstractmethod
    def default_model(self) -> str: ...

    @abstractmethod
    def complete(
        self, messages: list[Message], system_prompt: str = ""
    ) -> str: ...
