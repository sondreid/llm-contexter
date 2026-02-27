from pathlib import Path

from llm_context.config import APP_DIR

CONTEXTS_DIR = APP_DIR / "contexts"


def ensure_contexts_dir() -> None:
    CONTEXTS_DIR.mkdir(parents=True, exist_ok=True)


def list_contexts() -> list[str]:
    ensure_contexts_dir()
    return sorted(p.stem for p in CONTEXTS_DIR.glob("*.md"))


def load_context(name: str) -> str:
    path = CONTEXTS_DIR / f"{name}.md"
    if not path.exists():
        raise FileNotFoundError(
            f"Context '{name}' not found. Expected: {path}\n"
            f"Available: {', '.join(list_contexts()) or '(none)'}"
        )
    text = path.read_text().strip()
    if not text:
        raise ValueError(f"Context '{name}' is empty: {path}")
    return text


def create_context(name: str) -> Path:
    ensure_contexts_dir()
    path = CONTEXTS_DIR / f"{name}.md"
    if path.exists():
        raise FileExistsError(f"Context '{name}' already exists: {path}")
    path.write_text(f"# {name}\n\nAdd your context here.\n")
    return path
