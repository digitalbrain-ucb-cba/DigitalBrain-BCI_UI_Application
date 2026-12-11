"""Conexión con el robot UGOT mediante la librería ``ugot`` (la misma que usa ReadRealTime.py)."""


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
