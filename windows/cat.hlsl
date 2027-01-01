// The Mac shader, in HLSL.
struct Prim { float4 a, b, sh, up, info; };
struct U { float4 view, headC, headF, headL, headU, fur, fur2, eye, pupil, outline, lineC, inner, acc, p1, p2, p3, gaze, bounds; };
cbuffer C0 : register(b0) { U u; };
cbuffer C1 : register(b1) { Prim pr[100]; };
float4 vs(uint i : SV_VertexID) : SV_Position { float2 p = float2(i & 2, (i << 1) & 2); return float4(p * 2 - 1, 0, 1); }

float cross2(float2 a, float2 b) { return a.x * b.y - a.y * b.x; }
// Exact distance to a capsule whose ends have different radii.
float cone(float2 p, float2 a, float2 b, float ra, float rb) {
    float2 ba = b - a; float l2 = dot(ba, ba), dr = ra - rb;
    if (l2 <= dr * dr + 1e-4) return min(length(p - a) - ra, length(p - b) - rb);
    float l = sqrt(l2); float2 d = ba / l, q = p - a; float2 w = float2(abs(cross2(d, q)), dot(d, q));
    float s = dr / l, c = sqrt(1 - s * s), k = dot(w, float2(-s, c));
    if (k < 0) return length(w) - ra;
    if (k > c * l) return length(w - float2(0, l)) - rb;
    return dot(w, float2(c, s)) - ra;
}
float smin(float a, float b, float k) { if (k < .01) return min(a, b); float h = max(k - abs(a - b), 0.0) / k; return min(a, b) - h * h * k * .25; }
float cover(float d, float aa) { return clamp(.5 - d / aa, 0.0, 1.0); }
float hash(float2 p) { return frac(sin(dot(p, float2(41.3, 289.1))) * 43758.5); }
float vnoise(float2 q) { float2 i = floor(q), f = frac(q); f = f * f * (3 - 2 * f); return lerp(lerp(hash(i), hash(i + float2(1, 0)), f.x), lerp(hash(i + float2(0, 1)), hash(i + float2(1, 1)), f.x), f.y); }

// Subpixel coverage of a tapered quadratic, including depth at the sample.
// Unlike a single edge filter, opposing edges cancel as the width tends to zero.
float whisker(float2 p, Prim q, float depth, float aa) {
    float3 a = q.a.xyz, b = q.b.xyz, c = a + q.up.xyz;
    float2 lo = min(min(a.xy,b.xy),c.xy), hi = max(max(a.xy,b.xy),c.xy);
    if (any(p < lo-aa-q.a.w) || any(p > hi+aa+q.a.w)) return 0;

    float2 chord = b.xy - a.xy;
    float t = saturate(dot(p-a.xy,chord) / max(dot(chord,chord),1e-4));
    float3 v = 2*(c-a), accel = a-2*c+b;
    [unroll] for (int j=0; j<2; ++j) {
        float2 delta = a.xy + t*(v.xy + t*accel.xy) - p;
        float2 tangent = v.xy + 2*t*accel.xy;
        t = saturate(t - dot(delta,tangent) / max(dot(tangent,tangent),1e-4));
    }
    float3 pointOnHair = a + t*(v + t*accel);
    float d = length(p-pointOnHair.xy);
    float r = lerp(q.a.w,q.b.w,t);
    float filterRadius = .81*aa;
    float area = smoothstep(-filterRadius,filterRadius,d+r) - smoothstep(-filterRadius,filterRadius,d-r);
    float visible = smoothstep(-1.2, .65, pointOnHair.z-depth);
    float facing = smoothstep(-.09,.55,u.headF.z + .31*q.info.z*u.headL.z);
    float taper = smoothstep(.015,.20,t) * (1-smoothstep(.72,1,t));
    return area * visible * facing * taper * q.info.y;
}

float4 shade(float2 at) {
    float s = u.view.x, aa = 1.3 / s;
    float2 p = float2(at.x, u.view.y - at.y) / s;
    int n = int(u.view.z);
    float D = 1e3, best = -1e4, nearest = 1e3, S = 1e3, dh = 1e3, headZ = -1e4, dl = 1e3, legZ = -1e4;
    float dEar = 1e3, dEar2 = 1e3, contact = 1e3; int win = 0, near = 0; float wt = 0, nt = 0; float3 nrm = float3(0, 0, 1);
    float wA = 0;
    float3 torsoN = 0, tailN = 0;
    [loop] for (int i = 0; i < n; i++) {
        Prim q = pr[i];
        if (int(q.info.x) == 13) {
            wA = max(wA, whisker(p, q, best, aa));
            continue;
        }
        float d = cone(p, q.a.xy, q.b.xy, q.a.w, q.b.w);
        D = smin(D, d, q.up.w);
        float2 ba = q.b.xy - q.a.xy; float t = clamp(dot(p - q.a.xy, ba) / max(dot(ba, ba), 1e-3), 0.0, 1.0);
        float r = lerp(q.a.w, q.b.w, t), z = lerp(q.a.z, q.b.z, t);
        int part = int(q.info.x);
        if (part <= 1 || part == 9) {                                           // blend the normals of the same region, so the surface does not break into facets
            float2 o2 = p - lerp(q.a.xy, q.b.xy, t); float n2 = length(o2);
            float wgt = saturate(1 - max(d, 0.f) / 5.f);
            float3 weighted = float3(o2, sqrt(max(r * r - n2 * n2, 0.0))) / r * (wgt * wgt);
            if (part == 9) tailN += weighted; else torsoN += weighted;
        }
        if (d < nearest) { nearest = d; near = i; nt = t; }
        if (d < 0) {
            float2 off = p - lerp(q.a.xy, q.b.xy, t); float h = sqrt(max(r * r - dot(off, off), 0.0));
            float zz = z + h;
            if (zz > best) { best = zz; win = i; wt = t; nrm = float3(off, h) / r; }
        }
        if (part == 2) { if (d < dh) { dh = d; headZ = z; } }
        if ((part == 4 || part == 6) && d > 0 && d < dl) { dl = d; legZ = z; }
        if (part == 8) { if (q.info.w > 0) dEar = min(dEar, d); else dEar2 = min(dEar2, d); }
        // The shadow lies on the ground, so it is as squashed as the ground is.
        float2 gy = float2(1, 2.1); float ds = cone(p * gy, q.sh.xy * gy, q.sh.zw * gy, q.a.w * .85, q.b.w * .85);
        S = smin(S, ds, 6); if (part == 7) contact = min(contact, ds);
    }
    if (best < -9e3) { win = near; wt = nt; }
    Prim w = pr[win];
    int part = int(w.info.x), pat = int(u.p1.x);
    // A tail behind the body must not light a stripe across the chest.
    float3 blended = part == 9 ? tailN : torsoN;
    if ((part <= 1 || part == 9) && dot(blended,blended) > 1e-6) nrm = normalize(blended);
    float T = lerp(w.info.y, w.info.z, wt), dorsal = dot(nrm, w.up.xyz);
    float3 vF = u.headF.xyz, vL = u.headL.xyz, vU = u.headU.xyz;
    float2 hq = (p - u.headC.xy) / u.headC.w; float hh = 1 - dot(hq, hq);
    float3 hv = float3(hq, sqrt(max(hh, 0.0)));
    float f = dot(hv, vF), l = dot(hv, vL), uu = dot(hv, vU);
    bool isHead = part == 2 || part == 12;

    float3 col = u.fur.rgb; float m = 0;
    if (part <= 9 || part == 12) {
        if (pat == 1) {
            float wv = .04 * sin(dorsal * 5);
            if (part == 0 || part == 1) { float b = abs(frac((T + (part == 1 ? .1 : 0.0) + wv) * 3.4) - .5) * 2; m = smoothstep(0.0, .12, b - lerp(1.02, .60, clamp(dorsal * .75 + .55, 0.0, 1.0))); }
            else if (part == 9) { float b = abs(frac(T * 5.5) - .5) * 2; m = smoothstep(.0, .15, b - .5); }
            else if (part >= 3 && part <= 6) { float b = abs(frac(T * 4 + .2) - .5) * 2; m = smoothstep(.0, .15, b - .72) * step(.2, T); }
            else if (part == 2 && hh > 0) {
                float a = max(0.0, 1 - smoothstep(.35, .95, uu));
                [unroll] for (int k = -1; k <= 1; k++) { float len = k == 0 ? .30 : .42; m = max(m, (1 - smoothstep(.03, .065, abs(l - k * .2))) * smoothstep(len, len + .08, uu)); }
                if (abs(l) > .72) m = max(m, 1 - smoothstep(.03, .06, min(abs(uu - .02), abs(uu + .24))));
                
            }
        } else if (pat == 2) {
            if (part == 0) m = smoothstep(.12, .2, -dorsal - .1);
            if (part == 1) m = smoothstep(.0, .1, -dorsal - .15);
            if (part == 7) m = 1;
            if (part == 4 || part == 6) m = smoothstep(.72, .76, T);
            if (part == 9) m = smoothstep(.74, .76, T);
            if (part == 2 && hh > 0 && f > 0) m = max(smoothstep(.0, .06, .50 - length(float2(l * .95, uu + .52))), smoothstep(0.0, .03, .10 - abs(l) - max(0.0, uu) * .12) * step(uu, .7) * step(-.5, uu) * (u.p3.z == 1 ? 0.0 : 1.0));
            if (part == 12) m = step(dorsal, .25);
        } else if (pat == 3) {
            if (part == 0) m = step(.42, sin(T * 6.5 + 1.2) * .7 + dorsal * .75);
            if (part == 2 && hh > 0) m = step(.0, l * 1.1 + uu * .55 - .28 + .06 * sin(uu * 9));
            if (part == 8) m = w.info.w > 0 ? 1 : 0;
            if (part == 9) m = step(.35, T);
            if (part == 5) m = step(T, .3);
            if (u.p3.z == 4 && part == 8) m = 1;
        } else if (pat == 4) {
            if (part >= 7 && part <= 9) m = 1;
            if (part == 4 || part == 6) m = smoothstep(.45, 1.0, T);
            if (part == 2 && hh > 0) m = 1 - smoothstep(.45, .95, length(float2(l, uu + .22)) + (f < 0 ? 1.0 : 0.0));
            if (part == 12) m = 1;
        } else if (pat == 5) {
            float2 g = part == 2 ? float2(l, uu) * 2.6 + 7 : float2(T * 4 + part * 3.1, dorsal * 2.1 + 9);
            float2 c = floor(g), o = frac(g) - .5; float r = hash(c);
            m = r > .3 ? 1 - smoothstep(.2, .28, length(o - (r - .5) * .3)) : 0;
            if (part == 2 && f > .3 && uu < .25) m = 0;
            if (part == 7) m = 0;
        }
        col = lerp(col, u.fur2.rgb, clamp(m, 0.0, 1.0));
        if (u.p3.z == 1 && part == 7) col = u.inner.rgb;                       // fox socks
        if (u.p3.z == 3 && part == 12) col = u.fur2.rgb;                       // bear muzzle
        if (part == 8 && u.p3.z != 4) {                                        // inside of the ear
            float d = w.info.w > 0 ? dEar : dEar2, low = u.p3.z == 3 ? 1.0 : smoothstep(.12, .5, T);
            col = lerp(col, u.inner.rgb, cover(d + 2.9, aa * 2) * smoothstep(.15, .4, vF.z) * low);
        }
        if (u.p3.w > .5) {                                                     // a real coat: light it, and let the fur run along the bone
            float3 Ld = normalize(float3(-.42, .77, .47));
            float2 xy = hq * float2(.83, .95);
            float3 nh = normalize(float3(xy, sqrt(max(.04, 1-dot(xy,xy)))));
            float3 N = isHead ? nh : nrm;
            float dif = saturate(dot(N, Ld)), edge = pow(1 - saturate(N.z), 2.4);
            float2 ax = w.b.xy - w.a.xy; ax /= max(length(ax), 1e-3);              // the fur runs with the bone, and does not slide when the head turns
            float2 q2 = p - w.a.xy;
            float2 fq = isHead ? (p - u.headC.xy) * float2(1.8, .61) : float2(dot(q2, ax) * 1.8, dot(q2, float2(-ax.y, ax.x)) * .61);
            float fuzz = vnoise(fq)-.5;
            float sheen = pow(dif, 3) * (isHead ? .043 : .055);
            float rim = edge * (isHead ? .047 : .061) * (.4 + .6*dif);
            col = float3(.026,.026,.036) + float3(.85,.92,1.1) * (.016*dif + sheen + rim + fuzz*(.008+.015*dif));
            if (part == 8) col = lerp(col, u.inner.rgb * .39, saturate(T) * smoothstep(.2,.9,vF.z) * .65);
            // Local coordinates on the palm. Only the visible paw surface
            // can show its pads, and only while the wrist is turned out.
            if (part == 7 && w.info.w > 0) {
                float2 finger = normalize(w.b.xy - w.a.xy);
                float2 rel = p - w.a.xy;
                float2 pad = float2(abs(cross2(finger, rel)), dot(finger, rel));
                float mid = smin(length(pad - float2(1.12, -.53)) - 1.73,
                                 length((pad - float2(0, .67)) * float2(.88, 1)) - 1.64, .7);
                float toe = min(length(pad - float2(1.45,4.65)) - 1.18, length(pad - float2(4,3.2)) - 1.07);
                float contour = min(mid, toe);
                float face = cover(contour, aa) * w.info.w;
                float soft = .72 + .15 * nrm.z + .17 * saturate(-contour);
                col = lerp(col, float3(.34, .24, .27) * soft, face);
            }
            if (isHead && f > 0) {
                float2 cheek = float2(abs(l)-.52,uu+.29);
                col += float3(.021,.022,.029) * exp(-dot(cheek,cheek)*15);
                float2 pad = float2(abs(l)-.147,uu+.414);
                col += float3(.014,.014,.018) * exp(-dot(pad,pad)*49);
                col += float3(.014,.014,.018) * exp(-dot(float2(l,uu+.26),float2(l,uu+.26))*88);
                col *= 1-.30*exp(-dot(cheek-float2(-.05,.36),cheek-float2(-.05,.36))*12);
            }
        }
    } else if (part == 10) col = u.acc.rgb * lerp(.86, 1.0, clamp(nrm.y + .7, 0.0, 1.0));
    else if (part == 11) col = float3(.985, .98, .96) * lerp(.9, 1.0, clamp(nrm.y + .8, 0.0, 1.0));
    if (part == 11 && u.p2.z < 5 && u.p3.w == 1) col = float3(.95, .75, .25) * lerp(.8, 1.05, clamp(nrm.y + .7, 0.0, 1.0));

    // Gently darker towards the ground, which gives light coats some volume
    col *= lerp(float3(.945, .925, .90), ((float3)(1)), smoothstep(-3.0, -.6, (p.y - u.headC.y) / u.headC.w));

    // Soft crease where the head or a leg overlaps the body
    if (u.p3.w < .5 && !isHead && part != 8 && part < 10 && headZ > best && dh > 0) col = lerp(col, u.lineC.rgb, cover(abs(dh - .5) - .3, aa) * .85 * smoothstep(.12, .4, vF.z) * smoothstep(-.35, .75, dot(normalize(p - u.headC.xy), normalize(float2(-vF.x, -.45)))));
    if (u.p3.w < .5 && part < 8 && !isHead && legZ + 2 > best && dl < 2) col = lerp(col, u.lineC.rgb, cover(abs(dl - .4) - .25, aa) * .55);
    // the body right under the head sits in its shadow, and that is what separates the two
    if (!isHead && part < 10 && headZ > best && dh > 0 && dh < 7) col *= lerp(.70f, 1.f, dh / 7.f);

    // Face
    if (isHead && hh > 0 && f > 0) {
        float es = .245 * u.p2.w, ex = (u.p3.w > .5 ? .449 : .43);
        float2 e = float2(abs(l) - ex, uu - (u.p3.w > .5 ? -.031 : .03)) / es; float fw = max(aa / u.headC.w / es * 1.1 / max(.3, abs(f)), .02);
        if (abs(l) < 1) {
            int mode = int(u.p1.z); float open = u.p1.w;
            if (mode == 0 && open < .25) mode = 2;
            if (u.p3.w > .5 && (mode == 0 || mode == 4)) {
                float side = l >= 0 ? 1 : -1;
                float2 g = float2(e.x * side * lerp(1,.892,smoothstep(.65,.98,vF.z)),mode == 4 ? e.y : e.y / lerp(.25,1,open));
                float r = length(g);
                float blur = max(.02, .97*aa/u.headC.w/es / max(.55,f));
                float brightness = .245 + .755*smoothstep(-.58,.87,-g.y-.15*g.x);
                float3 iris = lerp(u.eye.rgb,float3(1,.79,.39),.62)*brightness;
                float3 glass = float3(.023,.025,.035)+float3(.035,.043,.054)*saturate(.6+g.y);
                float2 center = float2(0,.054) + (mode == 0 ? u.gaze.xy * open : float2(0,0));
                float3 eye = lerp(iris,glass,cover(length(g-center)-u.p3.y,blur));
                eye = lerp(eye,((float3)(1)),cover(length(g-float2(-.27,.35))-.155,blur));
                eye += .42*cover(length(g-float2(-.43,.135))-.065,blur);
                // The far eye disappears as its centre turns past the silhouette.
                float eyeDepth = .893*vF.z + side*ex*vL.z - .031*vU.z;
                float eyeVisible = smoothstep(.09,.36,eyeDepth);
                float lid = -2;
                if (mode == 4) {
                    // Petting: curved lids slide over a round eye, keeping the iris and glint in place.
                    float crease = abs(g.y - (.16 - .53*g.x*g.x)*(1-open));
                    lid = crease - 1.2*open*(1-.17*g.x*g.x);
                    float fold = cover(max(crease-.126,abs(g.x)-.96),blur);
                    col = lerp(col,float3(.44,.36,.24),fold*eyeVisible*(1-smoothstep(0,.46,open)));
                    eyeVisible *= smoothstep(.045,.45,open);
                }
                col = lerp(col,float3(.008,.007,.013),cover(max(r-1.18,lid-.08),blur)*eyeVisible);
                col = lerp(col,eye,cover(max(r-1,lid),blur)*eyeVisible);
            } else if (mode == 0) {
                float2 g = float2(e.x, e.y / lerp(.4, 1.0, open)); float r = length(g);
                col = lerp(col, u.eye.rgb, cover(r - 1, fw));
                col = lerp(col, u.pupil.rgb, cover(r - u.p3.y, fw));
                float gl = u.p3.w > .5 ? .19 : (u.p3.y > .8 ? .24 : .15);        // a glint, on the same side in both eyes
                col = lerp(col, ((float3)(1)), cover(length(g - float2(-.24, .30)) - gl, fw));
                if (u.p3.w > .5) col = lerp(col, ((float3)(1)), cover(length(g - float2(.26, -.28)) - .06, fw) * .7);
            } else if (mode == 3) {
                float r = length(e), a = atan2(e.y, e.x) / 6.28318 * (l > 0 ? 1 : -1);
                float sp = abs(frac(r * 2.1 - a - u.view.w * 1.5) - .5) * 2;
                col = lerp(col, u.eye.rgb, cover(r - 1.05, fw) * smoothstep(.35, .6, sp));
            } else {
                float sg = mode == 1 ? 1 : -1; float2 g = float2(e.x, (e.y * sg + .45));
                float arc = max(abs(length(g) - 1) - .17, -(g.y - .25));
                float3 ec = dot(abs(u.eye.rgb - u.fur.rgb), ((float3)(1))) > .5 && u.p3.y < .8 ? u.eye.rgb : u.pupil.rgb;
                if (dot(abs(ec - u.fur.rgb), ((float3)(1))) < .3) ec = u.eye.rgb;
                if (u.p3.w > .5 && mode == 2) ec = float3(.09,.083,.075);
                col = lerp(col, ec, cover(arc, fw));
            }
        }
        float fa = aa / u.headC.w * 1.2;
        if (u.p2.x > .03) {                                                     // open mouth
            float k = u.p2.x; float2 g = float2(l, uu + .42);
            float mth = max(length(g / float2(.20, .30 * k)) - 1, (g.y - .12 * k) / .2) * .2;
            col = lerp(col, float3(.66, .13, .18), cover(mth, fa));
            col = lerp(col, float3(.95, .50, .52), cover(max(mth, (length((g + float2(0, .22 * k)) / float2(.13, .12)) - 1) * .12), fa));
            float tooth = max(abs(abs(l) - .09) - .035 * clamp((g.y + .02) / (.12 * k) , 0.0, 1.0), -g.y - .02);
            col = lerp(col, ((float3)(1)), cover(max(tooth, mth), fa) * step(.4, k));
        }
        if (u.p2.y >= 0) {                                                      // loading spinner on the forehead
            float2 g = float2(l, uu - .52); float r = length(g), a = atan2(g.x, g.y) / 6.28318;
            float cell = floor(a * 8 + .5), ca = cell / 8 * 6.28318; float2 c = float2(sin(ca), cos(ca)) * .155;
            float on = frac(cell / 8 - u.p2.y);
            float3 sc = dot(u.fur.rgb, ((float3)(.33))) > .5 ? ((float3)(.1)) : ((float3)(1));
            col = lerp(col, sc, cover(length(g - c) - .036, fa) * lerp(.15, 1.0, on * on) * step(r, .3));
        }
    }
    if ((u.p2.z > 0 || u.p3.z == 1 || u.p3.z == 4) && isHead && vF.z > -.25) { // nose, sits on the muzzle tip
        float reach = u.p3.z == 1 ? 1.34 : (u.p3.z == 4 ? 1.36 : (u.p3.z == 3 ? 1.12 : .97));
        bool blackCat = u.p3.w > .5 && u.p3.z == 0;
        float2 c = u.headC.xy + (vF.xy * (blackCat ? 1.09 : reach) - vU.xy * (reach > 1.05 ? .24 : .26)) * u.headC.w;
        float2 g = (p - c) / u.headC.w; float3 nc = reach > 1.05 ? float3(.1, .07, .07) : (u.p3.w > .5 ? float3(.083, .085, .102) : float3(.93, .50, .55));
        float w2 = (reach > 1.05 ? .15 : .085) * max(.55, abs(vF.z)), h2 = reach > 1.05 ? .11 : .06;
        if (blackCat) {
            g += vU.xy * .064;
            w2 *= 1.17;
            g.x /= clamp(1+g.y*8,.38,1.2);
            nc *= .88 + .44*smoothstep(.0,.04,g.y);
        }
        col = lerp(col, nc, cover((length(g / float2(w2, h2)) - 1) * h2, aa / u.headC.w));
    }
    float4 result = 0;
    if (u.p3.w > .5) {                                                         // fur breaks up the edge, and there is no sticker outline
        // Cap displacement at small scales to avoid a sparkling silhouette.
        float fz = (vnoise((p - u.headC.xy) * 1.25) - .5) * min(.52, .58*s);
        float cover2 = cover(D + fz, aa);
        float sh = u.p3.x * (.85 * smoothstep(9.0, -12.0, S) + .75 * smoothstep(8.0, -5.0, contact));
        float4 c = float4(0, 0, 0, sh) * (1 - cover2) + float4(col, 1) * cover2;
        // A muted reflection on the coat and a darker silhouette beyond
        // the cheek. Composite once over the premultiplied cat and shadow.
        float3 hair = lerp(float3(.12,.112,.105),float3(.43,.416,.405),cover2);
        result = lerp(c, float4(hair,1), wA);
    } else {
        float inside = cover(D, aa), ow = u.p1.y, rim = cover(D - ow, aa);
        float shadow = u.p3.x * (.85 * smoothstep(9.0, -12.0, S) + .75 * smoothstep(8.0, -5.0, contact));
        float halo = .10 * smoothstep(ow + 3.5, ow, D);                         // keeps the white edge readable on white pages
        float4 c = float4(0, 0, 0, max(shadow, halo));
        c = c * (1 - rim) + float4(u.outline.rgb, 1) * rim;
        result = c * (1 - inside) + float4(col, 1) * inside;
    }
    return result;
}
// Coat markings have hard edges, so pixels where the colour changes are drawn from four samples.
float4 fs(float4 pos : SV_Position) : SV_Target {
    // Write transparent pixels outside the projected fur, whiskers and shadow.
    // The full target is reused, so discarding would leave the old pose behind.
    [branch] if (u.p3.w > .5 && (any(pos.xy < u.bounds.xy) || any(pos.xy > u.bounds.zw))) return 0;
    float4 c = shade(pos.xy); float3 e = fwidth(c.rgb);
    if (u.p3.w > .5 || max(e.x, max(e.y, e.z)) < .06) return c;                  // the fur is noise, so supersampling it would only cost frames
    return (shade(pos.xy + float2(-.125, -.375)) + shade(pos.xy + float2(.375, -.125)) + shade(pos.xy + float2(-.375, .125)) + shade(pos.xy + float2(.125, .375))) * .25;
}
