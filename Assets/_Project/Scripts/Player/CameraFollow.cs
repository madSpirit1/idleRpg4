using UnityEngine;

/// <summary>
/// Камера плавно следует за игроком и держит его в центре экрана.
/// У краёв карты камера упирается в границу и не показывает пустоту за картой.
/// Вешается на Main Camera автоматически при старте сцены.
/// </summary>
public class CameraFollow : MonoBehaviour
{
    [Header("Следование за игроком")]
    [Tooltip("Скорость догоняния камеры (больше — резче)")]
    public float followSharpness = 9f;

    [Tooltip("Запас за краем карты в мировых единицах, чтобы фишка у края не обрезалась")]
    public float edgePadding = 0.6f;

    private Camera _camera;
    private Transform _target;
    private float _height;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Bootstrap()
    {
        Camera main = Camera.main;
        if (main == null) return;

        if (main.GetComponent<CameraFollow>() == null)
        {
            main.gameObject.AddComponent<CameraFollow>();
        }
    }

    private void Awake()
    {
        _camera = GetComponent<Camera>();
        _height = transform.position.y;

        // Фон за пределами разведанной карты — тёмный, чтобы неразведанное выглядело как пустота
        if (_camera != null)
        {
            _camera.backgroundColor = new Color(0.035f, 0.04f, 0.055f, 1f);
        }
    }

    private void Start()
    {
        FindTarget();
        if (_target != null)
        {
            transform.position = ClampToMap(new Vector3(_target.position.x, _height, _target.position.z));
        }
    }

    private void LateUpdate()
    {
        if (_target == null)
        {
            FindTarget();
            if (_target == null) return;
        }

        Vector3 desired = ClampToMap(new Vector3(_target.position.x, _height, _target.position.z));

        float t = 1f - Mathf.Exp(-Mathf.Max(0.01f, followSharpness) * Time.deltaTime);
        transform.position = Vector3.Lerp(transform.position, desired, t);
    }

    private void FindTarget()
    {
        GridController player = FindAnyObjectByType<GridController>();
        if (player != null) _target = player.transform;
    }

    // Центр камеры держим на игроке, но не выходим за края карты
    private Vector3 ClampToMap(Vector3 desired)
    {
        GridGenerator grid = GridGenerator.Instance;
        if (grid == null || _camera == null) return desired;

        float halfHeight = _camera.orthographicSize;
        float halfWidth = halfHeight * _camera.aspect;

        // Визуальные тайлы занимают [0, width] x [0, height] мировых единиц
        float mapWidth = grid.width;
        float mapHeight = grid.height;
        float padding = Mathf.Max(0f, edgePadding);

        float minX = halfWidth - padding;
        float maxX = mapWidth - halfWidth + padding;
        float minZ = halfHeight - padding;
        float maxZ = mapHeight - halfHeight + padding;

        float x = minX > maxX ? mapWidth * 0.5f : Mathf.Clamp(desired.x, minX, maxX);
        float z = minZ > maxZ ? mapHeight * 0.5f : Mathf.Clamp(desired.z, minZ, maxZ);

        return new Vector3(x, _height, z);
    }
}
