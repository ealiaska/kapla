// Вода для Intro.cs. После правки собрать заново: powershell -ExecutionPolicy Bypass -File water.ps1
// Фигура задана расстоянием до поверхности: капли сливаются сами, как настоящая жидкость. Все размеры в точках WPF.
sampler2D Screen : register(s0); // снимок экрана под водой

float4 Area : register(c0);   // ширина, высота, время, рябь
float4 Head : register(c1);   // центр, радиус, радиус хвоста
float4 Tail : register(c2);   // направление хвоста, его длина, вязкость слияния
float4 Pill : register(c3);   // центр и половины сторон будущей капсулы
float4 Look : register(c4);   // толщина, затемнение, размытие, непрозрачность
float4 AX : register(c5);     // восемь малых капель: координаты и радиусы
float4 AY : register(c6);
float4 AR : register(c7);
float4 BX : register(c8);
float4 BY : register(c9);
float4 BR : register(c10);

float Field(float2 p)
{
    float k = Tail.w;
    float4 dx = p.x - AX, dy = p.y - AY;
    float sum = dot(exp((AR - sqrt(dx * dx + dy * dy)) / k), 1);
    dx = p.x - BX; dy = p.y - BY;
    sum += dot(exp((BR - sqrt(dx * dx + dy * dy)) / k), 1);

    // Капля: круг и сужающийся хвост уже него; вязкость делает переход вогнутым, как у настоящей капли.
    float root = max(Head.z * 0.56, Head.w);
    float2 q = p - Head.xy;
    float along = dot(q, Tail.xy), across = dot(q, float2(-Tail.y, Tail.x));
    across = sqrt(across * across + 40) - 2; // без складки посередине хвоста
    float b = min((root - Head.w) / Tail.z, 1), a = sqrt(max(1 - b * b, 0));
    float side = along * a - across * b;
    float body = side < 0 ? length(q) - root
        : side > a * Tail.z ? length(float2(across, along - Tail.z)) - Head.w
        : across * a + along * b - root;
    sum += exp(-body / k) + exp((Head.z - length(q)) / k);

    float radius = min(Pill.w, 26);
    float2 edge = abs(p - Pill.xy) - Pill.zw + radius;
    sum += exp(-(length(max(edge, 0)) + min(max(edge.x, edge.y), 0) - radius) / k);
    return -k * log(max(sum, 1e-25));
}

float4 main(float2 uv : TEXCOORD) : COLOR
{
    float2 p = uv * Area.xy;
    float time = Area.z;
    // Волны бегут по поверхности и слегка качают край.
    float2 wave = float2(sin(p.y * 0.055 + time * 3.1) + 0.6 * sin(p.x * 0.083 - time * 4.3 + p.y * 0.031),
                         sin(p.x * 0.061 - time * 2.7) + 0.6 * sin(p.y * 0.077 + time * 3.9 - p.x * 0.037));
    float2 s = p + wave * Area.w;
    float d = Field(s);
    float2 slope = float2(Field(s + float2(1, 0)) - d, Field(s + float2(0, 1)) - d);
    slope /= max(length(slope), 1);

    // Наклон поверхности: у края стекло круто уходит вниз, в середине плоское.
    float rise = 1 - saturate(-d / Look.x);
    float2 lean = slope * rise + wave * Area.w * 0.022;
    float up = sqrt(saturate(1 - dot(lean, lean)));

    // Преломление: у края видно то, что с другой стороны капли.
    float2 at = p - lean * (1 - up) * Look.x * 1.35;
    float2 near = Look.z / Area.xy, far = near * 2;
    at /= Area.xy;
    float3 color = tex2D(Screen, at).rgb * 2
        + tex2D(Screen, at + float2(near.x, 0)).rgb + tex2D(Screen, at - float2(near.x, 0)).rgb
        + tex2D(Screen, at + float2(0, near.y)).rgb + tex2D(Screen, at - float2(0, near.y)).rgb
        + tex2D(Screen, at + far * 0.7).rgb + tex2D(Screen, at - far * 0.7).rgb
        + tex2D(Screen, at + float2(far.x, -far.y) * 0.7).rgb + tex2D(Screen, at - float2(far.x, -far.y) * 0.7).rgb;
    color *= 0.1 * (1 - Look.y);

    float rim = 1 - up;
    color *= 1 - 0.38 * rim * rim;                                        // объём на светлом фоне
    color += 0.42 * rim * rim * saturate(0.55 - 0.6 * (lean.x + lean.y)); // свет слева сверху
    color += 0.30 * rim * saturate(lean.x * 0.7 + lean.y * 0.7);          // отсвет справа внизу
    float3 n = float3(lean, up);
    color += 0.95 * pow(saturate(dot(n, float3(-0.36, -0.48, 0.80))), 70);
    color += 0.22 * pow(saturate(dot(n, float3(0.42, 0.50, 0.757))), 14);
    color += 0.35 * smoothstep(-1.6, -0.6, d);                            // тонкая кромка

    float water = saturate(0.5 - d);
    float shade = 0.20 * exp(-max(d, 0) / 9) * (1 - water);
    return float4(saturate(color) * water, water + shade) * Look.w;
}
