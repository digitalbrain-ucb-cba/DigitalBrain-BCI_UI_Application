from contextlib import redirect_stdout
from io import StringIO
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

from digital_brain import cli
from digital_brain.domain.robot_control import (
    LOW_CONFIDENCE_KEEP,
    ROBOT_MODELS,
    RobotPolicy,
    parse_action_mapping,
)
from digital_brain.infrastructure import robot as robot_module
from digital_brain.infrastructure.capture import ExecutableCapture
from digital_brain.infrastructure.robot import RobotError, UgotRobot


class FakeUgot:
    """Sustituye ugot.UGOT: guarda cada llamada del SDK en ``calls``."""

    instances: list["FakeUgot"] = []

    def __init__(self) -> None:
        self.calls: list[tuple] = []
        FakeUgot.instances.append(self)

    def __getattr__(self, name: str):
        def record(*arguments: object) -> None:
            self.calls.append((name, *arguments))

        return record


def connected(model_id: str, speed: float = 15, turn: float = 30) -> tuple[UgotRobot, FakeUgot]:
    robot = UgotRobot(ROBOT_MODELS[model_id], "192.168.1.20", speed, turn, sdk_factory=FakeUgot)
    with patch.object(robot_module, "_check_reachable"):
        robot.connect()
    return robot, FakeUgot.instances[-1]


class RobotPolicyTests(unittest.TestCase):
    def test_each_label_gets_its_action_and_unknown_labels_stop(self) -> None:
        policy = RobotPolicy({"brazo_derecho": "forward", "pierna_izquierda": "backward"})
        self.assertEqual(policy.decide("brazo_derecho", 0.9), "forward")
        self.assertEqual(policy.decide("pierna_izquierda", 0.7), "backward")
        self.assertEqual(policy.decide("hombro", 0.99), "stop")

    def test_low_confidence_stops_or_keeps_the_previous_order(self) -> None:
        stops = RobotPolicy({"a": "forward"}, min_confidence=0.6)
        self.assertEqual(stops.decide("a", 0.9), "forward")
        self.assertEqual(stops.decide("a", 0.55), "stop")
        keeps = RobotPolicy({"a": "forward", "b": "turn_left"}, min_confidence=0.6, low_confidence=LOW_CONFIDENCE_KEEP)
        self.assertEqual(keeps.decide("a", 0.9), "forward")
        self.assertEqual(keeps.decide("b", 0.4), "forward")

    def test_models_without_probabilities_always_act(self) -> None:
        self.assertEqual(RobotPolicy({"a": "turn_right"}).decide("a", None), "turn_right")

    def test_invalid_configuration_is_rejected(self) -> None:
        with self.assertRaisesRegex(ValueError, "Acciones desconocidas: volar"):
            RobotPolicy({"a": "volar"})
        with self.assertRaises(ValueError):
            RobotPolicy({}, min_confidence=1.5)
        with self.assertRaisesRegex(ValueError, "etiqueta=acción"):
            parse_action_mapping(["sin_igual"])
        self.assertEqual(parse_action_mapping(["Adelante(Der)=forward"]), {"Adelante(Der)": "forward"})


class UgotRobotTests(unittest.TestCase):
    def test_spider_walks_strafes_and_stops_with_its_sdk_functions(self) -> None:
        robot, sdk = connected("spider")
        for action in ("forward", "strafe_left", "turn_right", "stop"):
            robot.execute(action)
        self.assertEqual(sdk.calls, [
            ("initialize", "192.168.1.20"),
            ("spider_move_speed", 0, 15),
            ("spider_move_speed", 2, 15),
            ("spider_turn_speed", 3, 30),
            ("spider_stop",),
        ])

    def test_speeds_are_clamped_to_the_model_limits(self) -> None:
        robot, sdk = connected("spider", speed=40, turn=100)
        robot.execute("forward")
        robot.execute("turn_left")
        self.assertEqual(sdk.calls[1:], [("spider_move_speed", 0, 25), ("spider_turn_speed", 2, 60)])

    def test_an_order_is_sent_only_when_it_changes(self) -> None:
        robot, sdk = connected("mecanum")
        for action in ("forward", "forward", "forward", "backward"):
            robot.execute(action)
        self.assertEqual(sdk.calls[1:], [("mecanum_move_speed", 0, 15), ("mecanum_move_speed", 1, 15)])

    def test_balance_vehicle_keeps_its_balance_while_connected(self) -> None:
        robot, sdk = connected("balance")
        robot.execute("forward")
        robot.execute("stop")
        robot.close()
        self.assertEqual(sdk.calls, [
            ("initialize", "192.168.1.20"),
            ("balance_start_balancing",),
            ("balance_move_speed", 0, 15),
            ("balance_move_speed", 0, 0),
            ("balance_move_speed", 0, 0),
            ("balance_stop_balancing",),
        ])

    def test_close_stops_the_robot(self) -> None:
        robot, sdk = connected("dog")
        robot.execute("forward")
        robot.close()
        self.assertEqual(sdk.calls[-1], ("dog_stop",))

    def test_models_that_cannot_strafe_reject_it(self) -> None:
        robot, _ = connected("dog")
        with self.assertRaisesRegex(RobotError, "no admite"):
            robot.execute("strafe_left")

    def test_invalid_ip_and_unreachable_robot_give_clear_errors(self) -> None:
        with self.assertRaisesRegex(RobotError, "IPv4"):
            UgotRobot(ROBOT_MODELS["spider"], "robot.local", 10, 10)
        robot = UgotRobot(ROBOT_MODELS["spider"], "127.0.0.1", 10, 10, sdk_factory=FakeUgot)
        with patch.object(robot_module.socket, "create_connection", side_effect=ConnectionRefusedError()):
            with self.assertRaisesRegex(RobotError, "misma red Wi-Fi"):
                robot.connect()


class RobotCliTests(unittest.TestCase):
    def setUp(self) -> None:
        FakeUgot.instances.clear()
        patches = [patch.object(robot_module, "_check_reachable"), patch.object(robot_module, "_load_sdk", return_value=FakeUgot)]
        for item in patches:
            item.start()
            self.addCleanup(item.stop)

    def test_predict_moves_the_robot_with_each_decision_and_stops_it_at_the_end(self) -> None:
        with tempfile.TemporaryDirectory() as temporary_directory:
            directory = Path(temporary_directory)
            (directory / "ConDumpAuto.exe").touch()
            (directory / "model.pkl").touch()

            class Classifier:
                def __init__(self, *_: object) -> None:
                    pass

                def predict_windows(self, _samples: object):
                    yield "brazo_derecho", 0.9
                    yield "pierna_izquierda", 0.4
                    raise KeyboardInterrupt

            arguments = [
                "digital-brain", "predict", str(directory), str(directory / "model.pkl"),
                "--robot-type", "spider", "--robot-ip", "192.168.1.20", "--robot-speed", "12",
                "--robot-action", "brazo_derecho=forward", "--robot-action", "pierna_izquierda=backward",
            ]
            with patch("sys.argv", arguments), patch.object(cli, "RealtimeClassifier", Classifier), \
                    patch.object(ExecutableCapture, "stream_samples", return_value=iter([])), redirect_stdout(StringIO()) as output:
                cli.main()
        self.assertEqual(output.getvalue().splitlines(), [
            "Robot conectado: Araña en 192.168.1.20",
            "Predicción: brazo_derecho | confianza: 90.0% | robot: forward",
            "Predicción: pierna_izquierda | confianza: 40.0% | robot: stop",
            "Predicción detenida.",
        ])
        self.assertEqual(FakeUgot.instances[0].calls[1:], [("spider_move_speed", 0, 12), ("spider_stop",), ("spider_stop",)])

    def test_robot_test_runs_the_action_and_then_stops(self) -> None:
        arguments = ["digital-brain", "robot-test", "--robot-type", "mecanum", "--robot-ip", "192.168.1.20",
                     "--action", "turn_left", "--seconds", "0"]
        with patch("sys.argv", arguments), redirect_stdout(StringIO()) as output:
            cli.main()
        self.assertEqual(output.getvalue().splitlines(), ["Robot conectado: Coche mecanum en 192.168.1.20", "Robot detenido."])
        self.assertEqual(FakeUgot.instances[0].calls[1:], [("mecanum_turn_speed", 2, 30), ("mecanum_stop",), ("mecanum_stop",)])

    def test_predict_rejects_robot_actions_without_a_robot_before_launching_the_capturer(self) -> None:
        with tempfile.TemporaryDirectory() as temporary_directory:
            directory = Path(temporary_directory)
            (directory / "ConDumpAuto.exe").touch()
            arguments = ["digital-brain", "predict", str(directory), str(directory / "m.pkl"), "--robot-action", "a=forward"]
            with patch("sys.argv", arguments), patch.object(cli, "RealtimeClassifier"), patch("subprocess.Popen") as popen:
                with patch("sys.stderr", StringIO()) as errors, self.assertRaises(SystemExit):
                    cli.main()
            popen.assert_not_called()
            self.assertIn("necesita --robot-type", errors.getvalue())

    def test_predict_rejects_an_action_the_model_cannot_do(self) -> None:
        with tempfile.TemporaryDirectory() as temporary_directory:
            directory = Path(temporary_directory)
            (directory / "ConDumpAuto.exe").touch()
            arguments = ["digital-brain", "predict", str(directory), str(directory / "m.pkl"), "--robot-type", "dog",
                         "--robot-ip", "192.168.1.20", "--robot-action", "a=strafe_left"]
            with patch("sys.argv", arguments), patch.object(cli, "RealtimeClassifier"):
                with patch("sys.stderr", StringIO()) as errors, self.assertRaises(SystemExit):
                    cli.main()
            self.assertIn("no admite: strafe_left", errors.getvalue())


if __name__ == "__main__":
    unittest.main()
