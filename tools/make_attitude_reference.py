#!/usr/bin/env python3
"""Reference values for Phase 10 (attitude dynamics & mass properties).

STDLIB ONLY — this machine has no SciPy and no NumPy (see PRECISION.md and
the Phase 7 generators alongside this file). Everything below is written out
long-hand in plain Python floats, which is exactly the point: the C# side must
match an INDEPENDENT implementation, not a transcription of itself.

Run:  python3 tools/make_attitude_reference.py
Paste the printed constants into the tests, naming this file in the comment.

Sections
  1. Parallel-axis / composition references (acceptance c)
  2. Torque-free asymmetric rigid body: conservation + the Dzhanibekov
     (intermediate-axis) flip, by RK4 on Euler's equations (acceptance b)
"""

import math

# --------------------------------------------------------------------------
# tiny vector / matrix helpers (no dependencies)
# --------------------------------------------------------------------------


def sub(a, b):
    return [a[i] - b[i] for i in range(3)]


def dot(a, b):
    return sum(a[i] * b[i] for i in range(3))


def cross(a, b):
    return [a[1] * b[2] - a[2] * b[1],
            a[2] * b[0] - a[0] * b[2],
            a[0] * b[1] - a[1] * b[0]]


def point_mass_tensor(m, d):
    """m*(|d|^2 E - d d^T) as the six stored components (Ixy = +int xy dm)."""
    d2 = dot(d, d)
    return dict(
        ixx=m * (d2 - d[0] * d[0]),
        iyy=m * (d2 - d[1] * d[1]),
        izz=m * (d2 - d[2] * d[2]),
        ixy=m * d[0] * d[1],
        ixz=m * d[0] * d[2],
        iyz=m * d[1] * d[2],
    )


def tensor_add(a, b):
    return {k: a[k] + b[k] for k in a}


def matrix_of(t):
    """The six stored components as the 3x3 matrix. Off-diagonals are NEGATED
    on the way in: the stored Ixy is +int xy dm, the matrix entry is -Ixy."""
    return [[t["ixx"], -t["ixy"], -t["ixz"]],
            [-t["ixy"], t["iyy"], -t["iyz"]],
            [-t["ixz"], -t["iyz"], t["izz"]]]


def components_of(m):
    """Inverse of matrix_of."""
    return dict(ixx=m[0][0], iyy=m[1][1], izz=m[2][2],
                ixy=-m[0][1], ixz=-m[0][2], iyz=-m[1][2])


def rotation_matrix(axis, angle):
    """Rodrigues: the ACTIVE rotation of a vector by `angle` about the unit
    `axis`, right-handed — the same convention as QuatD.Rotate (Hamilton)."""
    n = math.sqrt(dot(axis, axis))
    k = [axis[i] / n for i in range(3)]
    c, s, t = math.cos(angle), math.sin(angle), 1.0 - math.cos(angle)
    return [
        [c + t * k[0] * k[0], t * k[0] * k[1] - s * k[2], t * k[0] * k[2] + s * k[1]],
        [t * k[1] * k[0] + s * k[2], c + t * k[1] * k[1], t * k[1] * k[2] - s * k[0]],
        [t * k[2] * k[0] - s * k[1], t * k[2] * k[1] + s * k[0], c + t * k[2] * k[2]],
    ]


def mat_mul(a, b):
    return [[sum(a[i][k] * b[k][j] for k in range(3)) for j in range(3)]
            for i in range(3)]


def transpose(m):
    return [[m[j][i] for j in range(3)] for i in range(3)]


def rotated(t, axis, angle):
    """R.I.R^T — the tensor of a part whose own frame is rotated by R relative
    to the vessel frame, re-expressed in the vessel frame. The TRANSPOSED form
    R^T.I.R is what a one-token slip produces; it differs only in the SIGN of
    the products of inertia for a rotation about a principal axis, which is
    why the pin uses a general axis."""
    r = rotation_matrix(axis, angle)
    return components_of(mat_mul(mat_mul(r, matrix_of(t)), transpose(r)))


# --------------------------------------------------------------------------
# 1. composition references
# --------------------------------------------------------------------------


def rod_of_two_point_masses(m, d):
    """Two equal point masses at (+-d, 0, 0). Analytically diag(0, 2md^2, 2md^2)
    — zero about the rod axis, which is why InertiaTensor is only
    positive-SEMI-definite at construction."""
    a = point_mass_tensor(m, [+d, 0.0, 0.0])
    b = point_mass_tensor(m, [-d, 0.0, 0.0])
    return tensor_add(a, b)


def offset_stack():
    """A three-part stack with a genuinely off-axis part, so products of
    inertia are non-zero and the parallel-axis theorem is exercised in all six
    components. Parts are solid cylinders about their own centres, axis +Z:
        Ixx = Iyy = m(3r^2 + h^2)/12,  Izz = m r^2 / 2
    """
    parts = [
        # (mass kg, centre in vessel frame, radius m, height m)
        (1200.0, [0.0, 0.0, 0.0], 1.8, 6.0),     # core stage
        (300.0, [0.0, 0.0, 5.0], 1.2, 3.0),      # upper stage
        (45.0, [2.4, 0.0, -1.0], 0.6, 4.0),      # strap-on booster, off-axis
    ]
    total_m = sum(p[0] for p in parts)
    com = [sum(p[0] * p[1][i] for p in parts) / total_m for i in range(3)]

    total = dict(ixx=0.0, iyy=0.0, izz=0.0, ixy=0.0, ixz=0.0, iyz=0.0)
    for m, c, r, h in parts:
        lateral = m * (3.0 * r * r + h * h) / 12.0
        own = dict(ixx=lateral, iyy=lateral, izz=m * r * r / 2.0,
                   ixy=0.0, ixz=0.0, iyz=0.0)
        total = tensor_add(total, own)
        total = tensor_add(total, point_mass_tensor(m, sub(c, com)))
    return total_m, com, total


# --------------------------------------------------------------------------
# 2. torque-free asymmetric body — Euler's equations by RK4
# --------------------------------------------------------------------------


def euler_derivative(w, ix, iy, iz):
    """w_dot = I^-1 (-w x (I w)) for a diagonal tensor, torque free."""
    lx, ly, lz = ix * w[0], iy * w[1], iz * w[2]
    c = cross(w, [lx, ly, lz])
    return [-c[0] / ix, -c[1] / iy, -c[2] / iz]


def integrate_euler(w0, ix, iy, iz, dt, steps):
    """Classic RK4, same Butcher tableau as PhysicsIntegrator."""
    w = list(w0)
    for _ in range(steps):
        k1 = euler_derivative(w, ix, iy, iz)
        k2 = euler_derivative([w[i] + 0.5 * dt * k1[i] for i in range(3)], ix, iy, iz)
        k3 = euler_derivative([w[i] + 0.5 * dt * k2[i] for i in range(3)], ix, iy, iz)
        k4 = euler_derivative([w[i] + dt * k3[i] for i in range(3)], ix, iy, iz)
        w = [w[i] + dt * (k1[i] + 2.0 * k2[i] + 2.0 * k3[i] + k4[i]) / 6.0
             for i in range(3)]
    return w


def dzhanibekov(ix, iy, iz, w0, dt, max_seconds):
    """Time of the first intermediate-axis flip: spin is mostly about the
    INTERMEDIATE axis (y here) with a small perturbation, and w_y reverses
    sign. Returns (flip_time, w_at_flip, half_period_estimate)."""
    w = list(w0)
    t = 0.0
    steps = int(max_seconds / dt)
    first = None
    second = None
    for _ in range(steps):
        prev = w[1]
        w = integrate_euler(w, ix, iy, iz, dt, 1)
        t += dt
        if prev > 0.0 >= w[1] or prev < 0.0 <= w[1]:
            if first is None:
                first = (t, list(w))
            elif second is None:
                second = t
                break
    return first, second


def main():
    print("# ---- 1. composition (acceptance c) " + "-" * 40)
    rod = rod_of_two_point_masses(m=250.0, d=3.0)
    print("# rod: two 250 kg point masses at x = +-3 m, about the combined CoM")
    for k in ("ixx", "iyy", "izz", "ixy", "ixz", "iyz"):
        print(f"#   {k} = {rod[k]!r}")

    total_m, com, stack = offset_stack()
    print("# offset stack: 1200 kg core + 300 kg upper + 45 kg off-axis booster")
    print(f"#   mass = {total_m!r}")
    print(f"#   com  = ({com[0]!r}, {com[1]!r}, {com[2]!r})")
    for k in ("ixx", "iyy", "izz", "ixy", "ixz", "iyz"):
        print(f"#   {k} = {stack[k]!r}")

    # The rotated-part case. A GENERAL axis, so all three products of inertia
    # are non-zero and the transposed conjugation R^T.I.R is detectable in
    # every component rather than only in a sign.
    own = dict(ixx=100.0, iyy=200.0, izz=300.0, ixy=0.0, ixz=0.0, iyz=0.0)
    axis, angle = [1.0, 2.0, 3.0], 0.7
    rot = rotated(own, axis, angle)
    print("# rotated part: diag(100, 200, 300) turned 0.7 rad about (1,2,3)")
    for k in ("ixx", "iyy", "izz", "ixy", "ixz", "iyz"):
        print(f"#   {k} = {rot[k]!r}")
    wrong = components_of(mat_mul(mat_mul(transpose(rotation_matrix(axis, angle)),
                                          matrix_of(own)),
                                  rotation_matrix(axis, angle)))
    print("#   (the TRANSPOSED conjugation R^T.I.R would give, for contrast:)")
    for k in ("ixx", "iyy", "izz", "ixy", "ixz", "iyz"):
        print(f"#   {k} = {wrong[k]!r}")

    # And the same part mounted off-axis: rotation THEN parallel-axis shift,
    # which is what MassProperties.Part composes.
    offset = [0.4, -1.1, 2.0]
    mounted = tensor_add(rot, point_mass_tensor(50.0, offset))
    print("# mounted part: the same, 50 kg, centred at (0.4, -1.1, 2.0),")
    print("#               expressed about the ORIGIN of the vessel frame")
    for k in ("ixx", "iyy", "izz", "ixy", "ixz", "iyz"):
        print(f"#   {k} = {mounted[k]!r}")

    print()
    print("# ---- 2. torque-free asymmetric body (acceptance b) " + "-" * 24)
    ix, iy, iz = 1000.0, 2000.0, 3000.0
    w0 = [0.3, 0.7, 0.1]
    dt = 0.02
    for seconds in (60.0, 3600.0):
        w = integrate_euler(w0, ix, iy, iz, dt, int(seconds / dt))
        lx, ly, lz = ix * w[0], iy * w[1], iz * w[2]
        l0 = math.sqrt((ix * w0[0]) ** 2 + (iy * w0[1]) ** 2 + (iz * w0[2]) ** 2)
        e0 = 0.5 * (ix * w0[0] ** 2 + iy * w0[1] ** 2 + iz * w0[2] ** 2)
        l = math.sqrt(lx * lx + ly * ly + lz * lz)
        e = 0.5 * (ix * w[0] ** 2 + iy * w[1] ** 2 + iz * w[2] ** 2)
        print(f"# I = diag({ix}, {iy}, {iz}), w0 = {w0}, dt = {dt}, t = {seconds} s")
        print(f"#   w      = ({w[0]!r}, {w[1]!r}, {w[2]!r})")
        print(f"#   |L|    = {l!r}   rel drift {abs(l - l0) / l0:.3e}")
        print(f"#   E_rot  = {e!r}   rel drift {abs(e - e0) / e0:.3e}")

    print()
    print("# Dzhanibekov: spin about the INTERMEDIATE axis (y) + perturbation")
    ix, iy, iz = 1.0, 2.0, 3.0
    w0 = [0.05, 5.0, 0.0]
    first, second = dzhanibekov(ix, iy, iz, w0, dt=0.001, max_seconds=40.0)
    print(f"# I = diag({ix}, {iy}, {iz}), w0 = {w0}, dt = 0.001")
    print(f"#   first w_y sign change at t = {first[0]!r} s, w = "
          f"({first[1][0]!r}, {first[1][1]!r}, {first[1][2]!r})")
    print(f"#   second sign change at t = {second!r} s  (flip period)")


if __name__ == "__main__":
    main()
