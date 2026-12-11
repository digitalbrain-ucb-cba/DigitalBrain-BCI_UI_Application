"""Reglas para convertir las decisiones del clasificador en órdenes para el robot UGOT.

No depende del SDK del robot: decide *qué* hacer; ``infrastructure/robot.py`` se encarga de *cómo* enviarlo.
"""

from collections.abc import Mapping
from dataclasses import dataclass, field

FORWARD = "forward"
BACKWARD = "backward"
TURN_LEFT = "turn_left"
TURN_RIGHT = "turn_right"
STRAFE_LEFT = "strafe_left"
STRAFE_RIGHT = "strafe_right"
STOP = "stop"
ROBOT_ACTIONS = (FORWARD, BACKWARD, TURN_LEFT, TURN_RIGHT, STRAFE_LEFT, STRAFE_RIGHT, STOP)

# Qué hacer con una decisión poco segura: parar el robot o dejar que siga con la orden anterior.
LOW_CONFIDENCE_STOP = "stop"
LOW_CONFIDENCE_KEEP = "keep"
LOW_CONFIDENCE_OPTIONS = (LOW_CONFIDENCE_STOP, LOW_CONFIDENCE_KEEP)


@dataclass(frozen=True)
class RobotModel:
    """Montaje del kit UGOT y los límites de velocidad que acepta su SDK (``ugot`` 0.2.13)."""

    id: str
    name: str
    sdk_prefix: str
    speed_range: tuple[int, int]  # cm/s para avanzar o retroceder
    turn_range: tuple[int, int]  # grados/s para girar
    can_strafe: bool = False  # solo la araña se desplaza de lado
    keeps_balance: bool = False  # hay que activar el equilibrio antes de moverlo

    def actions(self) -> tuple[str, ...]:
        return ROBOT_ACTIONS if self.can_strafe else tuple(a for a in ROBOT_ACTIONS if a not in (STRAFE_LEFT, STRAFE_RIGHT))

    def clamp_speed(self, speed: float) -> int:
        return int(round(min(max(speed, self.speed_range[0]), self.speed_range[1])))

    def clamp_turn(self, speed: float) -> int:
        return int(round(min(max(speed, self.turn_range[0]), self.turn_range[1])))


ROBOT_MODELS: dict[str, RobotModel] = {
    model.id: model
    for model in (
        RobotModel("spider", "Araña", "spider", (0, 25), (0, 60), can_strafe=True),
        RobotModel("dog", "Perro cuadrúpedo", "dog", (0, 25), (0, 20)),
        RobotModel("mecanum", "Coche mecanum", "mecanum", (5, 80), (5, 280)),
        RobotModel("transform", "Vehículo transformable", "transform", (5, 80), (5, 280)),
        RobotModel("balance", "Vehículo de equilibrio", "balance", (5, 80), (5, 360), keeps_balance=True),
    )
}


@dataclass
class RobotPolicy:
    """Decide la orden para cada predicción.

    Una etiqueta sin acción asignada detiene el robot. Si la confianza del modelo no llega a ``min_confidence``, el robot se
    detiene o mantiene la orden anterior según ``low_confidence``. Un modelo sin probabilidades (confianza ``None``) siempre actúa.
    """

    actions: Mapping[str, str]
    min_confidence: float = 0.6
    low_confidence: str = LOW_CONFIDENCE_STOP
    _last: str = field(default=STOP, init=False)

    def __post_init__(self) -> None:
        unknown = sorted({action for action in self.actions.values() if action not in ROBOT_ACTIONS})
        if unknown:
            raise ValueError(f"Acciones desconocidas: {', '.join(unknown)}. Válidas: {', '.join(ROBOT_ACTIONS)}.")
        if not 0 <= self.min_confidence <= 1:
            raise ValueError("La confianza mínima debe estar entre 0 y 1.")
        if self.low_confidence not in LOW_CONFIDENCE_OPTIONS:
            raise ValueError(f"Opción de confianza baja desconocida: {self.low_confidence}.")

    def decide(self, label: object, confidence: float | None) -> str:
        if confidence is not None and confidence < self.min_confidence:
            action = self._last if self.low_confidence == LOW_CONFIDENCE_KEEP else STOP
        else:
            action = self.actions.get(str(label), STOP)
        self._last = action
        return action


def parse_action_mapping(items: list[str] | None) -> dict[str, str]:
    """Convierte ``["brazo_derecho=forward", …]`` (argumentos de la CLI) en un diccionario etiqueta → acción."""
    mapping: dict[str, str] = {}
    for item in items or []:
        label, separator, action = item.rpartition("=")
        if not separator or not label.strip() or not action.strip():
            raise ValueError(f"«{item}» no tiene la forma etiqueta=acción.")
        mapping[label.strip()] = action.strip()
    return mapping
