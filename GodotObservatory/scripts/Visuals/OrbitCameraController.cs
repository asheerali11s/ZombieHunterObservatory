using Godot;

namespace ZombieHunterObservatory.Visuals;

public partial class OrbitCameraController : Node3D
{
    private const float DefaultYaw = 0.65f;
    private const float DefaultPitch = -0.58f;
    private const float DefaultDistance = 14.5f;

    private Camera3D _camera = null!;
    private ObservatoryGraphController _graph = null!;

    private float _yaw = DefaultYaw;
    private float _pitch = DefaultPitch;
    private float _distance = DefaultDistance;
    private Vector3 _target = Vector3.Zero;

    private float _targetYaw = DefaultYaw;
    private float _targetPitch = DefaultPitch;
    private float _targetDistance = DefaultDistance;
    private Vector3 _focusTarget = Vector3.Zero;

    private bool _isOrbiting;
    private bool _isPanning;

    public override void _Ready()
    {
        _camera = GetNode<Camera3D>("Camera3D");
        _graph = GetParent().GetNode<ObservatoryGraphController>("ObservatoryGraph");
        ApplyCameraTransform();
    }

    public void ResetView()
    {
        _targetYaw = DefaultYaw;
        _targetPitch = DefaultPitch;
        _targetDistance = DefaultDistance;
        _focusTarget = Vector3.Zero;
    }

    public void FocusOnNode(int pid)
    {
        Vector3? pos = _graph.GetNodeWorldPosition(pid);
        if (pos is Vector3 worldPos)
        {
            _focusTarget = worldPos;
            _targetDistance = Mathf.Clamp(_targetDistance, 5.5f, 9.5f);
        }
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event.IsActionPressed("reset_view"))
        {
            ResetView();
            return;
        }

        if (@event is InputEventMouseButton mb)
        {
            if (mb.ButtonIndex == MouseButton.Right)
            {
                if (mb.ShiftPressed)
                {
                    _isPanning = mb.Pressed;
                    _isOrbiting = false;
                }
                else
                {
                    _isOrbiting = mb.Pressed;
                    _isPanning = false;
                }
            }
            else if (mb.ButtonIndex == MouseButton.Middle)
            {
                _isPanning = mb.Pressed;
            }
            else if (mb.ButtonIndex == MouseButton.WheelUp && mb.Pressed)
            {
                _targetDistance = Mathf.Clamp(_targetDistance - 1.25f, 4.5f, 28.0f);
            }
            else if (mb.ButtonIndex == MouseButton.WheelDown && mb.Pressed)
            {
                _targetDistance = Mathf.Clamp(_targetDistance + 1.25f, 4.5f, 28.0f);
            }
            else if (mb.ButtonIndex == MouseButton.Left && mb.Pressed)
            {
                TryPickNode(mb.Position);
            }
        }
        else if (@event is InputEventMouseMotion mm)
        {
            if (_isOrbiting)
            {
                _targetYaw -= mm.Relative.X * 0.0065f;
                _targetPitch = Mathf.Clamp(_targetPitch - mm.Relative.Y * 0.0065f, -1.35f, -0.12f);
            }
            else if (_isPanning)
            {
                Basis camBasis = _camera.GlobalTransform.Basis;
                Vector3 right = camBasis.X;
                Vector3 forward = new Vector3(camBasis.Z.X, 0, camBasis.Z.Z).Normalized();
                float panScale = _targetDistance * 0.0018f;
                _focusTarget += (-right * mm.Relative.X - forward * mm.Relative.Y) * panScale;
            }
        }
    }

    public override void _Process(double delta)
    {
        float t = (float)Math.Clamp(delta * 10.0, 0.0, 1.0);
        _yaw = Mathf.Lerp(_yaw, _targetYaw, t);
        _pitch = Mathf.Lerp(_pitch, _targetPitch, t);
        _distance = Mathf.Lerp(_distance, _targetDistance, t);
        _target = _target.Lerp(_focusTarget, t);

        ApplyCameraTransform();
    }

    private void ApplyCameraTransform()
    {
        Vector3 offset = new Vector3(
            Mathf.Sin(_yaw) * Mathf.Cos(_pitch),
            -Mathf.Sin(_pitch),
            Mathf.Cos(_yaw) * Mathf.Cos(_pitch)
        ) * _distance;

        _camera.GlobalPosition = _target + offset;
        _camera.LookAt(_target, Vector3.Up);
    }

    private void TryPickNode(Vector2 screenPos)
    {
        Vector3 rayOrigin = _camera.ProjectRayOrigin(screenPos);
        Vector3 rayDir = _camera.ProjectRayNormal(screenPos);
        var query = PhysicsRayQueryParameters3D.Create(rayOrigin, rayOrigin + rayDir * 120.0f);
        query.CollideWithBodies = true;

        var result = GetWorld3D().DirectSpaceState.IntersectRay(query);
        if (result.Count > 0 && result.TryGetValue("collider", out Variant colliderVar))
        {
            if (colliderVar.AsGodotObject() is Node collider && collider.GetParent() is ProcessNodeVisual nodeVisual)
            {
                _graph.SelectNode(nodeVisual.Pid);
                return;
            }
        }
    }
}
