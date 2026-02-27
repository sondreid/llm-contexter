import uuid

import typer
from rich import print as rprint
from rich.table import Table

from llm_context.config import load_config, save_config
from llm_context.context_store import create_context, list_contexts, load_context
from llm_context.job_manager import list_jobs, load_job, run_job_sync, save_job, submit_job_background
from llm_context.models import AppConfig, Job
from llm_context.providers.cli import CLI_PROVIDERS, get_cli_provider

app = typer.Typer(help="Contexter - CLI for preloading context into LLM tools")
context_app = typer.Typer(help="Manage context definitions")
app.add_typer(context_app, name="context")


@app.command()
def launch(
    provider: str = typer.Argument(..., help=f"CLI provider ({', '.join(CLI_PROVIDERS)})"),
    preload: list[str] = typer.Option([], "-p", "--preload", help="Context name(s) to preload"),
) -> None:
    """Load context and launch an interactive CLI session."""
    if not preload:
        rprint("[yellow]No context specified. Launching without preloaded context.[/yellow]")
        context_text = ""
    else:
        parts = []
        for name in preload:
            try:
                parts.append(load_context(name))
            except (FileNotFoundError, ValueError) as e:
                rprint(f"[red]Error:[/red] {e}")
                raise typer.Exit(1)
        context_text = "\n\n---\n\n".join(parts)

    try:
        cli = get_cli_provider(provider)
    except ValueError as e:
        rprint(f"[red]Error:[/red] {e}")
        raise typer.Exit(1)

    try:
        cli.verify_binary()
    except FileNotFoundError as e:
        rprint(f"[red]Error:[/red] {e}")
        raise typer.Exit(1)

    if context_text:
        rprint(f"[green]Launching {provider} with context: {', '.join(preload)}[/green]")
    else:
        rprint(f"[green]Launching {provider}[/green]")

    cli.launch(context_text)


@context_app.command("list")
def context_list() -> None:
    """List available contexts."""
    contexts = list_contexts()
    if not contexts:
        rprint("No contexts found. Create one with: contexter context create <name>")
        return
    for name in contexts:
        rprint(f"  {name}")


@context_app.command("create")
def context_create(name: str = typer.Argument(..., help="Context name")) -> None:
    """Create a new context file."""
    try:
        path = create_context(name)
        rprint(f"[green]Created:[/green] {path}")
        rprint(f"Edit the file to add your context content.")
    except FileExistsError as e:
        rprint(f"[red]Error:[/red] {e}")
        raise typer.Exit(1)


@context_app.command("show")
def context_show(name: str = typer.Argument(..., help="Context name")) -> None:
    """Show a context's content."""
    try:
        text = load_context(name)
        rprint(text)
    except (FileNotFoundError, ValueError) as e:
        rprint(f"[red]Error:[/red] {e}")
        raise typer.Exit(1)


@app.command()
def prompt(
    text: str = typer.Argument(..., help="Prompt text to send"),
    provider: str = typer.Option("", help="Provider name (anthropic/openai)"),
    model: str = typer.Option("", help="Model name override"),
) -> None:
    """Send a prompt and print the response (synchronous)."""
    job = Job(id=str(uuid.uuid4())[:8], prompt=text, provider=provider, model=model)
    job = run_job_sync(job)
    if job.error:
        rprint(f"[red]Error:[/red] {job.error}")
        raise typer.Exit(1)
    rprint(job.response)


@app.command()
def submit(
    text: str = typer.Argument(..., help="Prompt text to submit"),
    provider: str = typer.Option("", help="Provider name"),
    model: str = typer.Option("", help="Model name override"),
) -> None:
    """Submit a prompt as a background job."""
    job = submit_job_background(text, provider=provider, model=model)
    rprint(f"Job submitted: [bold]{job.id}[/bold]")


@app.command()
def status(job_id: str = typer.Argument(..., help="Job ID")) -> None:
    """Check the status of a job."""
    try:
        job = load_job(job_id)
    except FileNotFoundError:
        rprint(f"[red]Job not found:[/red] {job_id}")
        raise typer.Exit(1)
    rprint(f"ID:       {job.id}")
    rprint(f"Status:   {job.status.value}")
    rprint(f"Provider: {job.provider}")
    rprint(f"Model:    {job.model}")
    rprint(f"Created:  {job.created_at}")
    if job.response:
        rprint(f"\n[bold]Response:[/bold]\n{job.response}")
    if job.error:
        rprint(f"\n[red]Error:[/red] {job.error}")


@app.command()
def jobs() -> None:
    """List all jobs."""
    all_jobs = list_jobs()
    if not all_jobs:
        rprint("No jobs found.")
        return
    table = Table(title="Jobs")
    table.add_column("ID")
    table.add_column("Status")
    table.add_column("Provider")
    table.add_column("Prompt")
    table.add_column("Created")
    for j in all_jobs:
        table.add_row(
            j.id,
            j.status.value,
            j.provider,
            j.prompt[:50] + ("..." if len(j.prompt) > 50 else ""),
            str(j.created_at),
        )
    rprint(table)


@app.command()
def config() -> None:
    """Show current configuration."""
    cfg = load_config()
    for key, value in cfg.model_dump().items():
        rprint(f"{key}: {value}")


@app.command()
def config_set(
    key: str = typer.Argument(..., help="Config key"),
    value: str = typer.Argument(..., help="Config value"),
) -> None:
    """Set a configuration value."""
    cfg = load_config()
    data = cfg.model_dump()
    if key not in data:
        rprint(f"[red]Unknown config key:[/red] {key}")
        rprint(f"Available: {', '.join(data.keys())}")
        raise typer.Exit(1)
    data[key] = value
    cfg = AppConfig(**data)
    save_config(cfg)
    rprint(f"Set {key} = {value}")
