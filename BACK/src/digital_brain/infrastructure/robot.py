"""Adaptador del robot UGOT (UBTECH) sobre su SDK de Python ``ugot``."""

from contextlib import redirect_stdout
import io
import ipaddress
import socket
from typing import Any

from digital_brain.domain.robot_control import (
    BACKWARD,
    FORWARD,
    STOP,
    STRAFE_LEFT,
    STRAFE_RIGHT,
    TURN_LEFT,
    TURN_RIGHT,
    RobotModel,
)

UGOT_PORT = 50051  # puerto gRPC que abre ugot.initialize
CONNECT_TIMEOUT_SECONDS = 3.0

# Constantes de dirección de ugot.src.enum.E_Model (Direction y SDirection).
_FORWARD, _BACKWARD, _LEFT, _RIGHT = 0, 1, 2, 3


class RobotError(RuntimeError):
    """El robot no está disponible o rechazó una orden."""


class UgotRobot:
    """Envía las órdenes de ``robot_control`` a un montaje UGOT por Wi-Fi.

    Solo envía una orden cuando cambia: los comandos de velocidad del SDK mantienen el movimiento hasta la siguiente orden.
    """

    def __init__(self, model: RobotModel, ip: str, speed: float, turn_speed: float, sdk_factory: Any = None) -> None:
        try:
            ipaddress.IPv4Address(ip)
        except ValueError as error:
            raise RobotError(f"«{ip}» no es una dirección IPv4 válida.") from error
        self.model = model
        self.ip = ip
        self.speed = model.clamp_speed(speed)
        self.turn_speed = model.clamp_turn(turn_speed)
        self._sdk_factory = sdk_factory
        self._robot: Any = None
        self._current: str | None = None

    def connect(self) -> None:
        _check_reachable(self.ip)
        factory = self._sdk_factory or _load_sdk()
        robot = factory()
        try:
            # initialize imprime la dirección: no debe mezclarse con las líneas que lee la interfaz.
            with redirect_stdout(io.StringIO()):
                robot.initialize(self.ip)
            if self.model.keeps_balance:
                self._call(robot, "start_balancing")
        except RobotError:
            raise
        except Exception as error:  # el SDK lanza errores de gRPC sin una clase común
            raise RobotError(f"El robot en {self.ip} no respondió: {error}") from error
        self._robot = robot
        self._current = None

    def execute(self, action: str) -> bool:
        """Envía la orden si es distinta de la anterior. Devuelve ``True`` si se envió."""
        if self._robot is None:
            raise RobotError("El robot no está conectado.")
        if action == self._current:
            return False
        if action not in self.model.actions():
            raise RobotError(f"El montaje {self.model.name} no admite la acción {action}.")
        try:
            self._send(action)
        except RobotError:
            raise
        except Exception as error:
            raise RobotError(f"Se perdió la conexión con el robot en {self.ip}: {error}") from error
        self._current = action
        return True

    def close(self) -> None:
        """Detiene el robot (y su equilibrio, si lo tiene). No lanza errores: se llama al terminar, pase lo que pase."""
        if self._robot is None:
            return
        try:
            self._send(STOP)
            if self.model.keeps_balance:
                self._call(self._robot, "stop_balancing")
        except Exception:
            pass
        self._robot = None
        self._current = None

    def _send(self, action: str) -> None:
        robot = self._robot
        if action == FORWARD:
            self._call(robot, "move_speed", _FORWARD, self.speed)
        elif action == BACKWARD:
            self._call(robot, "move_speed", _BACKWARD, self.speed)
        elif action == TURN_LEFT:
            self._call(robot, "turn_speed", _LEFT, self.turn_speed)
        elif action == TURN_RIGHT:
            self._call(robot, "turn_speed", _RIGHT, self.turn_speed)
        elif action == STRAFE_LEFT:
            self._call(robot, "move_speed", _LEFT, self.speed)  # spider_move_speed: 2 = desplazar a la izquierda
        elif action == STRAFE_RIGHT:
            self._call(robot, "move_speed", _RIGHT, self.speed)
        elif self.model.keeps_balance:
            # El vehículo de equilibrio no tiene *_stop: velocidad 0 lo deja quieto sin perder el equilibrio.
            self._call(robot, "move_speed", _FORWARD, 0)
        else:
            self._call(robot, "stop")

    def _call(self, robot: Any, name: str, *arguments: object) -> None:
        method = getattr(robot, f"{self.model.sdk_prefix}_{name}", None)
        if method is None:
            raise RobotError(f"El SDK ugot instalado no tiene {self.model.sdk_prefix}_{name}: actualízalo con pip install -U ugot.")
        with redirect_stdout(io.StringIO()):
            method(*arguments)


def _check_reachable(ip: str) -> None:
    try:
        with socket.create_connection((ip, UGOT_PORT), timeout=CONNECT_TIMEOUT_SECONDS):
            pass
    except OSError as error:
        raise RobotError(
            f"No se pudo conectar con el robot en {ip}:{UGOT_PORT}. Comprueba que está encendido, que la IP es la que muestra "
            "su pantalla y que el PC está en la misma red Wi-Fi."
        ) from error


def _load_sdk() -> Any:
    try:
        from ugot import ugot
    except ImportError as error:
        raise RobotError("Falta el SDK del robot. Instálalo en el entorno del backend con: pip install ugot") from error
    return ugot.UGOT


# Comprobación de conexión de la pantalla Configuración (comando robot-check).
def check_connection(ip: str) -> None:
    """Inicializa la conexión con el robot en ``ip``; lanza ``RuntimeError`` si no se puede."""
    try:
        from ugot import ugot
    except ImportError as error:
        raise RuntimeError("Falta la librería «ugot» en el Python del backend (pip install ugot).") from error
    try:
        robot = ugot.UGOT()
        robot.initialize(ip)
    except Exception as error:  # la librería no documenta sus excepciones
        raise RuntimeError(f"No se pudo conectar con el robot en {ip}: {error}") from error
