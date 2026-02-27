import os
from pathlib import Path

import yaml

from llm_context.models import AppConfig

APP_DIR = Path.home() / ".llm-context"
JOBS_DIR = APP_DIR / "jobs"
CONFIG_PATH = APP_DIR / "config.yaml"


def ensure_dirs() -> None:
    APP_DIR.mkdir(parents=True, exist_ok=True)
    JOBS_DIR.mkdir(parents=True, exist_ok=True)


def load_config() -> AppConfig:
    ensure_dirs()
    if CONFIG_PATH.exists():
        with open(CONFIG_PATH) as f:
            data = yaml.safe_load(f) or {}
        return AppConfig(**data)
    config = AppConfig()
    save_config(config)
    return config


def save_config(config: AppConfig) -> None:
    ensure_dirs()
    with open(CONFIG_PATH, "w") as f:
        yaml.dump(config.model_dump(), f, default_flow_style=False)


def get_api_key(provider: str) -> str:
    env_map = {
        "anthropic": "ANTHROPIC_API_KEY",
        "openai": "OPENAI_API_KEY",
    }
    env_var = env_map.get(provider, "")
    key = os.environ.get(env_var, "")
    if not key:
        raise ValueError(f"Set {env_var} environment variable for {provider}")
    return key
