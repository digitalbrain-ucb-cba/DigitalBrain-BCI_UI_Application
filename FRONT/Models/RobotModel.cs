namespace DigitalBrain.UI.Models;

/// <summary>
/// Montaje del kit UGOT que el backend sabe mover (<c>--robot-type</c>). Los límites son los del SDK <c>ugot</c>; el mínimo de
/// avance y giro se sube a 1 en la araña y el perro porque con 0 no se moverían. Debe coincidir con <c>ROBOT_MODELS</c>
/// de <c>BACK/src/digital_brain/domain/robot_control.py</c>.
/// </summary>
/// <param name="Id">Valor de <c>--robot-type</c>.</param>
/// <param name="Title">Nombre visible.</param>
/// <param name="CanStrafe">Puede desplazarse de lado sin girar.</param>
public sealed record RobotModel(
    string Id,
    string Title,
    double MinSpeed,
    double MaxSpeed,
    double MinTurnSpeed,
    double MaxTurnSpeed,
    bool CanStrafe = false)
{
    public static readonly RobotModel Spider = new("spider", "Araña", 1, 25, 1, 60, CanStrafe: true);

    public static readonly IReadOnlyList<RobotModel> All =
    [
        Spider,
        new("dog", "Perro cuadrúpedo", 1, 25, 1, 20),
        new("mecanum", "Coche mecanum", 5, 80, 5, 280),
        new("transform", "Vehículo transformable", 5, 80, 5, 280),
        new("balance", "Vehículo de equilibrio", 5, 80, 5, 360),
    ];

    /// <summary>Línea bajo el nombre en la tarjeta del montaje.</summary>
    public string Subtitle => $"hasta {MaxSpeed:0} cm/s · {MaxTurnSpeed:0} °/s";

    /// <summary>Órdenes que admite este montaje, en el orden en que se ofrecen.</summary>
    public IReadOnlyList<RobotAction> Actions =>
        RobotAction.All.Where(action => CanStrafe || !action.IsStrafe).ToArray();

    public static RobotModel FromId(string? id) => All.FirstOrDefault(model => model.Id == id) ?? Spider;

    public override string ToString() => Title;
}

/// <summary>Orden que se envía al robot (<c>--robot-action etiqueta=Id</c>).</summary>
public sealed record RobotAction(string Id, string DisplayName, bool IsStrafe = false)
{
    public static readonly RobotAction Forward = new("forward", "Avanzar");
    public static readonly RobotAction Backward = new("backward", "Retroceder");
    public static readonly RobotAction TurnLeft = new("turn_left", "Girar a la izquierda");
    public static readonly RobotAction TurnRight = new("turn_right", "Girar a la derecha");
    public static readonly RobotAction StrafeLeft = new("strafe_left", "Desplazar a la izquierda", IsStrafe: true);
    public static readonly RobotAction StrafeRight = new("strafe_right", "Desplazar a la derecha", IsStrafe: true);
    public static readonly RobotAction Stop = new("stop", "Detenerse");

    public static readonly IReadOnlyList<RobotAction> All = [Forward, Backward, TurnLeft, TurnRight, StrafeLeft, StrafeRight, Stop];

    public static RobotAction? FromId(string? id) => All.FirstOrDefault(action => action.Id == id);

    // ComboStyle dibuja el elemento elegido con ToString().
    public override string ToString() => DisplayName;
}
