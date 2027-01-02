using System.Text.Json;

namespace SpaceBattle.Lib;

public class Ship : IMovingObject, IRotatingObject, IFuelable, IShapedObject
{
    public const string HullShape = "Ship";
    public string Shape => HullShape;
    public const int DefaultHealth = 100;
    private readonly object _id;
    private readonly List<IDomainEvent> _domainEvents = new();
    private NVector _position;
    private NVector _velocity;
    private Angle _angle;
    private Angle _angleVelocity;
    private int _fuelLevel;
    private int _fuelConsumption;
    private int _maxHealth;
    private int _health;

    public object Id => _id;

    public IReadOnlyList<IDomainEvent> DomainEvents => _domainEvents.AsReadOnly();

    public NVector Position
    {
        get => _position;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            _ = value + _velocity;
            _position = value;
        }
    }

    public double Speed { get; private set; }

    public NVector Velocity
    {
        get => _velocity;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            _ = _position + value;
            SetMotion(value, ShipHeadingMath.Magnitude(value));
        }
    }

    // A heading change projects the same speed onto the integer grid.
    internal void SetMotion(NVector velocity, double speed)
    {
        _velocity = velocity;
        Speed = speed;
    }

    public Angle Angle
    {
        get => _angle;
        set => _angle = value ?? throw new ArgumentNullException(nameof(value));
    }

    public Angle AngleVelocity
    {
        get => _angleVelocity;
        set => _angleVelocity = value ?? throw new ArgumentNullException(nameof(value));
    }

    public int FuelLevel
    {
        get => _fuelLevel;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _fuelLevel = value;
        }
    }

    public int FuelConsumption
    {
        get => _fuelConsumption;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _fuelConsumption = value;
        }
    }

    public int MaxHealth
    {
        get => _maxHealth;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _maxHealth = value;
            if (_health > value) _health = value;
        }
    }

    public int Health
    {
        get => _health;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, _maxHealth);
            _health = value;
        }
    }

    public Ship(
        object id,
        NVector position,
        NVector velocity,
        Angle direction,
        int fuelLevel,
        int fuelConsumption,
        Angle? angleVelocity = null,
        int health = DefaultHealth,
        int maxHealth = DefaultHealth,
        double? speed = null)
    {
        ArgumentNullException.ThrowIfNull(id);
        ArgumentOutOfRangeException.ThrowIfNegative(fuelLevel);
        ArgumentOutOfRangeException.ThrowIfNegative(fuelConsumption);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxHealth);
        ArgumentOutOfRangeException.ThrowIfNegative(health);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(health, maxHealth);
        ArgumentNullException.ThrowIfNull(position);
        ArgumentNullException.ThrowIfNull(velocity);
        _ = position + velocity;
        ArgumentNullException.ThrowIfNull(direction);

        _id = id;
        _position = position;
        _velocity = velocity;
        Speed = speed ?? ShipHeadingMath.Magnitude(velocity);
        if (!double.IsFinite(Speed) || Speed < 0)
            throw new ArgumentOutOfRangeException(nameof(speed));
        _angle = direction;
        _angleVelocity = angleVelocity ?? new Angle(new int[] { 0, direction.Denominator });
        _fuelLevel = fuelLevel;
        _fuelConsumption = fuelConsumption;
        _maxHealth = maxHealth;
        _health = health;
    }

    public void Move()
    {
        ApplyTransactionalMove(Position + Velocity, BurnFuelForMove());
    }

    internal int BurnFuelForMove()
    {
        if (FuelLevel < FuelConsumption)
        {
            throw new InvalidOperationException("Недостаточно топлива для выполнения перемещения.");
        }

        return FuelLevel - FuelConsumption;
    }

    internal void ApplyTransactionalMove(NVector newPosition, int newFuelLevel)
    {
        var oldPos = Position;
        var burned = FuelLevel - newFuelLevel;
        FuelLevel = newFuelLevel;
        Position = newPosition;

        _domainEvents.Add(new PositionChangedEvent(Id, oldPos, newPosition));
        _domainEvents.Add(new FuelBurnedEvent(Id, newFuelLevel, burned));
    }

    public void ClearDomainEvents()
    {
        _domainEvents.Clear();
    }

    public ShipSnapshot CreateSnapshot()
    {
        int[] posCoords = new int[Position.Size];
        for (int i = 0; i < Position.Size; i++)
        {
            posCoords[i] = Position[i];
        }

        int[] velCoords = new int[Velocity.Size];
        for (int i = 0; i < Velocity.Size; i++)
        {
            velCoords[i] = Velocity[i];
        }

        return new ShipSnapshot
        {
            ShipId = Id.ToString() ?? string.Empty,
            Position = posCoords,
            Velocity = velCoords,
            Speed = ShipHeadingMath.SpeedForSnapshot(Velocity, Speed),
            Direction = new int[] { Angle.Degrees, Angle.Denominator },
            AngleVelocity = new int[] { AngleVelocity.SignedSteps, AngleVelocity.Denominator },
            FuelLevel = FuelLevel,
            FuelConsumption = FuelConsumption,
            Health = Health,
            MaxHealth = MaxHealth
        };
    }

    public string ToJson()
    {
        return JsonSerializer.Serialize(CreateSnapshot());
    }

    public static Ship FromSnapshot(ShipSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var (position, velocity, direction) = snapshot switch
        {
            { Position: { } pos, Velocity: { } vel, Direction: { Length: 2 } dir } => (pos, vel, dir),
            _ => throw new ArgumentException("Снимок корабля содержит некорректные геометрические данные.", nameof(snapshot))
        };

        var angleVelocity = snapshot.AngleVelocity switch
        {
            null => null,
            { Length: 2 } raw => new Angle(raw),
            _ => throw new ArgumentException("Снимок корабля содержит некорректную угловую скорость.", nameof(snapshot))
        };

        var maxHealth = snapshot.MaxHealth ?? DefaultHealth;
        var health = snapshot.Health ?? maxHealth;

        return new Ship(
            snapshot.ShipId,
            new NVector(position),
            new NVector(velocity),
            new Angle(direction),
            snapshot.FuelLevel,
            snapshot.FuelConsumption,
            angleVelocity,
            health,
            maxHealth,
            snapshot.Speed
        );
    }

    public static Ship FromJson(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);

        var snapshot = JsonSerializer.Deserialize<ShipSnapshot>(json)
            ?? throw new InvalidOperationException("Не удалось восстановить состояние корабля из JSON.");

        return FromSnapshot(snapshot);
    }
}
