"""Background worker entry point (stub)."""


def run_worker(job_id: str) -> None:
    from llm_context.job_manager import load_job, run_job_sync

    job = load_job(job_id)
    run_job_sync(job)


if __name__ == "__main__":
    import sys

    if len(sys.argv) != 2:
        print("Usage: python -m llm_context.worker <job_id>")
        sys.exit(1)
    run_worker(sys.argv[1])
