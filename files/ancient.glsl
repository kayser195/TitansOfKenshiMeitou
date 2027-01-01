// The ancient leviathan's skin: grey hide, sand on its back, old lichen, pale scars and bare red skin where a plate is gone.
// Everything comes from bind, the vertex as modelled (x to its left, y up, z ahead), so no picture is needed.
// It runs on the body and on the shell. The shell marks its parts by whole numbers added to its uv (textures repeat): 2 on plates, 4 on cracks and weapons.
// Not by vertex colours: MeitouClient keeps marks of its own in them.
const int SCARS = 16;
const vec4 SCAR[80] = vec4[80](
    vec4(22.3, 67.6, -3.9, 1.13), vec4(23.0, 63.4, -7.0, 1.13), vec4(22.9, 58.7, -10.6, 1.13), vec4(20.6, 53.0, -15.6, 1.13), vec4(8.3, 44.6, -25.6, 1.13),
    vec4(25.2, 66.6, -9.0, 1.47), vec4(25.7, 63.1, -12.0, 1.47), vec4(25.6, 58.9, -15.5, 1.47), vec4(23.2, 53.8, -20.5, 1.47), vec4(11.4, 46.1, -29.0, 1.47),
    vec4(27.4, 65.7, -14.3, 1.13), vec4(27.8, 62.7, -17.3, 1.13), vec4(26.9, 58.6, -21.6, 1.13), vec4(23.6, 53.2, -27.7, 1.13), vec4(4.4, 45.4, -38.0, 1.13),
    vec4(29.0, 64.9, -19.8, 1.47), vec4(28.9, 63.1, -22.3, 1.47), vec4(28.3, 60.6, -25.5, 1.47), vec4(26.9, 57.4, -27.0, 1.47), vec4(24.1, 53.4, -30.6, 1.47),
    vec4(27.6, 137.4, -25.9, 2.80), vec4(50.4, 130.3, -33.1, 2.80), vec4(63.4, 122.7, -42.7, 2.80), vec4(58.3, 114.3, -57.4, 2.80), vec4(39.9, 101.6, -81.2, 2.80),
    vec4(62.0, 106.3, -28.9, 1.60), vec4(63.1, 114.2, -34.0, 1.60), vec4(62.9, 121.9, -40.3, 1.60), vec4(61.9, 128.2, -46.8, 1.60), vec4(61.4, 133.5, -53.2, 1.60),
    vec4(-1.5, 61.9, 77.7, 1.33), vec4(2.9, 56.9, 79.3, 1.33), vec4(7.2, 51.4, 79.6, 1.33), vec4(11.1, 45.8, 78.1, 1.33), vec4(14.9, 40.0, 75.5, 1.33),
    vec4(-4.4, 53.5, 79.9, 0.87), vec4(-0.6, 49.7, 81.4, 0.87), vec4(3.1, 45.4, 81.7, 0.87), vec4(6.5, 41.1, 80.8, 0.87), vec4(9.7, 36.7, 79.1, 0.87),
    vec4(36.2, 34.8, 22.1, 0.80), vec4(38.4, 35.9, 19.2, 0.80), vec4(39.9, 36.0, 15.5, 0.80), vec4(40.4, 34.6, 11.9, 0.80), vec4(36.9, 31.4, 5.3, 0.80),
    vec4(36.4, 29.6, 22.2, 0.80), vec4(38.5, 30.7, 19.7, 0.80), vec4(39.8, 31.0, 16.3, 0.80), vec4(39.7, 29.8, 12.3, 0.80), vec4(34.6, 26.6, 5.3, 0.80),
    vec4(36.8, 24.4, 22.4, 0.80), vec4(38.2, 25.4, 20.0, 0.80), vec4(38.8, 25.7, 17.2, 0.80), vec4(38.2, 25.2, 13.7, 0.80), vec4(33.0, 22.6, 7.1, 0.80),
    vec4(53.4, 31.2, -25.0, 1.07), vec4(55.4, 30.7, -27.2, 1.07), vec4(55.7, 28.9, -31.4, 1.07), vec4(55.6, 25.6, -36.0, 1.07), vec4(55.0, 21.2, -41.0, 1.07),
    vec4(51.0, 24.9, -30.1, 0.80), vec4(52.5, 24.6, -32.1, 0.80), vec4(53.6, 23.2, -34.9, 0.80), vec4(54.3, 20.4, -37.9, 0.80), vec4(54.6, 16.4, -41.4, 0.80),
    vec4(-27.6, 68.8, -13.7, 1.33), vec4(-28.2, 65.6, -16.4, 1.33), vec4(-28.1, 61.9, -19.3, 1.33), vec4(-26.4, 57.6, -22.7, 1.33), vec4(-22.6, 52.2, -25.0, 1.33),
    vec4(-51.2, 61.7, -18.7, 1.33), vec4(-55.7, 58.6, -19.0, 1.33), vec4(-58.2, 55.1, -20.1, 1.33), vec4(-60.6, 51.4, -21.1, 1.33), vec4(-62.6, 47.5, -22.2, 1.33),
    vec4(-52.5, 68.1, -19.5, 1.33), vec4(-57.0, 64.5, -20.8, 1.33), vec4(-60.2, 59.8, -22.8, 1.33), vec4(-62.9, 54.2, -24.9, 1.33), vec4(-64.9, 47.8, -27.2, 1.33));
const int BARES = 17;
const vec3 BARE[17] = vec3[17](
    vec3(-8.4, 172.0, -73.0),
    vec3(-18.5, 79.4, 38.6),
    vec3(-27.5, 98.3, -34.0),
    vec3(-35.8, 162.7, -63.8),
    vec3(46.1, 157.2, -83.2),
    vec3(25.6, 61.6, 34.4),
    vec3(16.3, 134.3, -11.4),
    vec3(23.0, 62.9, 17.6),
    vec3(-26.1, 62.5, 32.9),
    vec3(-11.3, 183.6, -130.8),
    vec3(39.8, 82.0, -23.6),
    vec3(-53.0, 90.4, -52.6),
    vec3(-30.5, 166.9, -79.5),
    vec3(-1.1, 70.9, 50.9),
    vec3(25.4, 82.3, -32.1),
    vec3(35.6, 160.5, -109.0),
    vec3(-62.5, 105.7, -30.8));

const float PLATE = 0.215;
const vec3 TINT = vec3(1.02, 1.0, 0.97);
float hash(vec3 p)
{
    p = fract(p * 0.3183099 + vec3(0.71, 0.113, 0.419));
    p *= 17.0;
    return fract(p.x * p.y * p.z * (p.x + p.y + p.z));
}

float grain(vec3 p)
{
    vec3 i = floor(p), f = fract(p);
    f = f * f * (3.0 - 2.0 * f);
    float near = mix(mix(hash(i), hash(i + vec3(1.0, 0.0, 0.0)), f.x), mix(hash(i + vec3(0.0, 1.0, 0.0)), hash(i + vec3(1.0, 1.0, 0.0)), f.x), f.y);
    float far = mix(mix(hash(i + vec3(0.0, 0.0, 1.0)), hash(i + vec3(1.0, 0.0, 1.0)), f.x), mix(hash(i + vec3(0.0, 1.0, 1.0)), hash(i + vec3(1.0, 1.0, 1.0)), f.x), f.y);
    return mix(near, far, f.z);
}

float cloud(vec3 p) { return grain(p) * 0.55 + grain(p * 2.13 + vec3(7.1, 3.3, 5.7)) * 0.29 + grain(p * 4.41 + vec3(1.7, 9.2, 2.9)) * 0.16; }

// Distance to the nearest scar as a share of its width: 0 in the middle, 1 at the edge, 9 far away.
float scar(vec3 b, float rough)
{
    float best = 9.0;
    for (int s = 0; s < SCARS; s++)
    {
        vec4 middle = SCAR[s * 5 + 2];
        vec3 off = b - middle.xyz, reach = SCAR[s * 5].xyz - middle.xyz, other = SCAR[s * 5 + 4].xyz - middle.xyz;
        float far = max(length(reach), length(other)) + 8.0;
        if (dot(off, off) > far * far) continue;
        for (int k = 0; k < 4; k++)
        {
            vec3 a = SCAR[s * 5 + k].xyz, d = SCAR[s * 5 + k + 1].xyz - a;
            float t = clamp(dot(b - a, d) / dot(d, d), 0.0, 1.0), along = (float(k) + t) * 0.25;
            float width = middle.w * (0.25 + 1.0 * sin(3.1416 * clamp(along, 0.03, 0.97))) * (0.45 + 0.95 * rough);
            best = min(best, length(b - a - d * t) / width);
        }
    }

    return best;
}

float bare(vec3 b, float rough)
{
    float best = 99.0;
    for (int i = 0; i < BARES; i++) best = min(best, length(b - BARE[i]));
    return 1.0 - smoothstep(9.5, 11.5, best + (rough - 0.5) * 6.0);
}

void ancient(inout vec3 albedo, inout float gloss, vec2 uv, vec3 b)
{
    bool shell = uv.x > 1.5;
    if (shell) albedo *= albedo;            // the shell's picture holds square roots of the real colours, so the dark ones keep their detail
    if (uv.x > 3.5) return;
    // Plates: PLATE is how bright they are (0.05 as dark as the hide, 0.30 the white of the look test), TINT how warm.
    if (shell) albedo = PLATE * TINT * mix(1.0, dot(albedo, vec3(0.299, 0.587, 0.114)) / 0.069, 0.45) * mix(vec3(1.0), albedo / max(dot(albedo, vec3(0.333)), 0.001), 0.3);

    float big = cloud(b * 0.045), mid = cloud(b * 0.16 + vec3(31.0)), fine = grain(b * 1.3);
    if (!shell)
    {
        // The game's own hide keeps its drawing and takes the shell's colour.
        float light = dot(albedo, vec3(0.299, 0.587, 0.114));
        vec3 hide = mix(vec3(0.062, 0.054, 0.045), vec3(0.135, 0.118, 0.096), smoothstep(0.3, 0.7, mid));
        albedo = mix(albedo, hide * (0.55 + 0.45 * light / 0.12), 0.7);
    }

    float back = b.y - (125.0 - 0.5 * b.z);
    float dust = smoothstep(-32.0, -4.0, back) * smoothstep(0.42, 0.66, mid) * 0.45;
    albedo = mix(albedo, shell ? PLATE * vec3(1.18, 0.98, 0.74) : vec3(0.265, 0.205, 0.140), dust);
    float moss = smoothstep(0.545, 0.62, big) * smoothstep(0.34, 0.52, mid) * smoothstep(-55.0, -15.0, back);
    albedo = mix(albedo, vec3(0.072, 0.080, 0.036) * (0.7 + 0.6 * fine) * (shell ? 0.6 + 4.0 * PLATE : 1.0), moss * 0.75);

    if (!shell)
    {
        float red = bare(b, mid);
        albedo = mix(albedo, mix(vec3(0.045, 0.024, 0.018), vec3(0.098, 0.052, 0.038), mid) * (0.75 + 0.5 * fine), red);
        gloss = mix(gloss, max(gloss, 0.32), red);
    }

    float s = scar(b, mid) + (fine - 0.5) * 0.35;
    if (s < 2.0)
    {
        albedo *= 1.0 - 0.55 * smoothstep(1.9, 1.05, s);                                     // the dark swollen edge
        vec3 tissue = mix(vec3(0.255, 0.190, 0.150), vec3(0.130, 0.078, 0.058), smoothstep(0.55, 0.0, s) * (0.35 + 0.65 * fine));
        albedo = mix(albedo, tissue, smoothstep(1.05, 0.75, s));
    }
}

// The part of a leviathan under the mouse glows. meitouCharacterValue.x: the part's number (0: none, 8: all of it); bind: the vertex as modelled
// (x to its left, y up, z ahead). The regions follow the bones the mesh hangs on (tools/Mesh).
float edge(float at, float from) { return smoothstep(from - 2.5, from + 2.5, at); }

float region(int part, vec3 b)
{
    if (part == 8) return 1.0;   // the hill: all of it
    float head = edge(b.z, 47.0) * edge(-b.y, -103.0);
    float front = edge(b.z, -1.0) * (1.0 - head) * edge(abs(b.x), 13.0) * edge(-b.y, -66.0);
    float hind = edge(-b.z, 15.0) * edge(abs(b.x), 24.0) * edge(-b.y, -72.0);
    float left = step(0.0, b.x);
    if (part == 1) return front * left;
    if (part == 2) return front * (1.0 - left);
    if (part == 3) return hind * left;
    if (part == 4) return hind * (1.0 - left);
    if (part == 5) return head;
    float body = (1.0 - head) * (1.0 - front) * (1.0 - hind), chest = edge(b.z, -10.0);
    return part == 6 ? body * chest : part == 7 ? body * (1.0 - chest) : 0.0;
}


// Blood on him from the second stage on, meitouCharacterValue.y: how much. Splashes, and runs down the sides from them.
void bleed(inout vec3 albedo, inout float gloss, vec2 uv, vec3 b, float much)
{
    if (uv.x > 3.5) return;
    bool shell = uv.x > 1.5;
    float big = cloud(b * 0.055 + vec3(17.0, 3.0, 41.0)), run = cloud(vec3(b.x * 0.30, b.y * 0.035, b.z * 0.30) + vec3(5.0, 23.0, 9.0)), fine = grain(b * 1.1 + vec3(3.0));
    float dry = (1.0 - much) * 0.22;
    big -= dry; run -= dry;
    float splash = smoothstep(0.50, 0.56, big + (fine - 0.5) * 0.10), runs = smoothstep(0.55, 0.60, run + (fine - 0.5) * 0.05) * smoothstep(0.40, 0.50, big);
    float drops = smoothstep(0.72, 0.76, grain(b * 0.55 + vec3(11.0))) * smoothstep(0.38, 0.46, big);
    float wet = clamp(max(splash, max(runs, drops)), 0.0, 1.0) * smoothstep(0.0, 0.15, much) * (shell ? 1.0 : 0.7);
    vec3 red = mix(vec3(0.120, 0.006, 0.004), vec3(0.042, 0.003, 0.003), smoothstep(0.35, 0.65, cloud(b * 0.13)));
    albedo = mix(albedo, red * (0.8 + 0.4 * fine), wet * 0.93);
    gloss = mix(gloss, max(gloss, 0.42), wet);
}

void hookSurface(inout vec3 albedo, inout float gloss, inout float metal, inout float alpha, vec2 uv, vec4 meshColour, vec3 bind)
{
    ancient(albedo, gloss, uv, bind);
    if (meitouCharacterValue.y > 0.0) bleed(albedo, gloss, uv, bind, meitouCharacterValue.y);
    int part = int(meitouCharacterValue.x + 0.5);
    if (part <= 0) return;
    float lit = region(part, bind);
    meitouCharacterEmissive = vec3(1.0, 0.42, 0.08) * lit * (0.22 + 1.1 * dot(albedo, vec3(0.333)));
}
