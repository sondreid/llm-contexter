from datetime import datetime
from enum import Enum

from pydantic import BaseModel, Field


class Message(BaseModel):
    role: str
    content: str


class JobStatus(str, Enum):
    pending = "pending"
    running = "running"
    completed = "completed"
    failed = "failed"


class Job(BaseModel):
    id: str
    status: JobStatus = JobStatus.pending
    provider: str = ""
    model: str = ""
    prompt: str = ""
    response: str | None = None
    error: str | None = None
    created_at: datetime = Field(default_factory=datetime.now)
    updated_at: datetime = Field(default_factory=datetime.now)


class AppConfig(BaseModel):
    default_provider: str = "anthropic"
    anthropic_model: str = "claude-sonnet-4-20250514"
    openai_model: str = "gpt-4o"
    base_system_prompt: str = "You are a helpful assistant."
