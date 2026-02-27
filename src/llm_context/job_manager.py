import json
import uuid
from datetime import datetime

from llm_context.config import JOBS_DIR, ensure_dirs, get_api_key, load_config
from llm_context.models import Job, JobStatus, Message
from llm_context.providers import get_provider


def save_job(job: Job) -> None:
    ensure_dirs()
    path = JOBS_DIR / f"{job.id}.json"
    with open(path, "w") as f:
        json.dump(job.model_dump(mode="json"), f, indent=2, default=str)


def load_job(job_id: str) -> Job:
    path = JOBS_DIR / f"{job_id}.json"
    with open(path) as f:
        return Job(**json.load(f))


def list_jobs() -> list[Job]:
    ensure_dirs()
    jobs = []
    for path in sorted(JOBS_DIR.glob("*.json")):
        with open(path) as f:
            jobs.append(Job(**json.load(f)))
    return jobs


def run_job_sync(job: Job) -> Job:
    config = load_config()
    provider_name = job.provider or config.default_provider
    model = job.model or getattr(config, f"{provider_name}_model", "")
    api_key = get_api_key(provider_name)
    provider = get_provider(provider_name, api_key=api_key, model=model)

    job.status = JobStatus.running
    job.updated_at = datetime.now()
    save_job(job)

    try:
        messages = [Message(role="user", content=job.prompt)]
        job.response = provider.complete(messages, system_prompt=config.base_system_prompt)
        job.status = JobStatus.completed
    except Exception as e:
        job.error = str(e)
        job.status = JobStatus.failed

    job.updated_at = datetime.now()
    save_job(job)
    return job


def submit_job_background(prompt: str, provider: str = "", model: str = "") -> Job:
    job = Job(id=str(uuid.uuid4())[:8], prompt=prompt, provider=provider, model=model)
    save_job(job)
    # TODO: launch background worker
    return job
