import os
import shutil
from abc import ABC, abstractmethod


class CLIProvider(ABC):
    @property
    @abstractmethod
    def name(self) -> str: ...

    @property
    @abstractmethod
    def binary(self) -> str: ...

    @abstractmethod
    def build_command(self, context: str) -> list[str]: ...

    def verify_binary(self) -> str:
        path = shutil.which(self.binary)
        if path is None:
            raise FileNotFoundError(
                f"'{self.binary}' not found on PATH. "
                f"Install it or ensure it is available."
            )
        return path

    def launch(self, context: str) -> None:
        binary_path = self.verify_binary()
        cmd = self.build_command(context)
        cmd[0] = binary_path
        os.execvp(binary_path, cmd)
