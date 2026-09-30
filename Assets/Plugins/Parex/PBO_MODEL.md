# The Model and Its Boundary Conditions

Presentation notes for the Budj Bim preferential Bayesian optimization (PBO) framework.

The terrain is **known** — a LiDAR DEM of 6,600 years of Gunditjmara engineering. The **hydrology is not**.
So we fix the physics and the ground, and search only over how water enters at the boundary. Each refinement
of that boundary condition is a term added to one equation.

> Equations use `$…$` / `$$…$$` LaTeX math — renders in GitHub, Obsidian, VS Code (with a math extension),
> Typora, and Pandoc/Marp for slides.

---

## 1. Two nested problems

We do not optimize a simulation. We optimize a *belief* about which hydraulic regimes a knowledge holder
judges realistic. An outer preference loop searches the parameters $\theta$; an inner forward model turns each
$\theta$ into a simulation to look at.

$$
\theta \;\xrightarrow{\;\text{forward model}\;}\; M(\theta) \;\xrightarrow{\;\text{a person judges}\;}\; \text{preference}
$$

Everything below defines the forward model $M$ and — crucially — *where* $\theta$ enters it. It enters in
exactly one place: the boundary condition.

---

## 2. The forward model (fixed)

On the interior of the domain $\Omega$, depth $h$ and the inter-column flux $\mathbf{q}$ co-evolve: mass is
conserved, and the flux **accelerates** down the gradient of the water-surface elevation $H$. This is the
whole of the physics, and none of it changes between the boundary models that follow.

$$
\partial_t h = -\nabla\!\cdot\mathbf{q},
\qquad
\partial_t \mathbf{q} = -\kappa\,\nabla H
$$

$$
H = z_b + h,
\qquad h \ge 0,
\qquad \lvert\mathbf{q}\rvert \le h
\qquad \text{in } \Omega
$$

- $z_b$ — bed elevation: the **DEM**, including every channel and weir. Known and fixed.
- $\mathbf{q}$ — inter-column flux. It **has memory** (accumulates frame to frame), which is what makes this
  *dynamic-wave* rather than a flux that instantly follows the slope.
- $\kappa$ — a **lumped** conveyance (the solver's damping $\times$ speed). Viscosity damps $\mathbf{q}$, and
  the flux is capped so a column never drains more than it holds, keeping $h \ge 0$.

Flow through the channels is therefore an **outcome** of terrain and head — never something we prescribe.

### Verified against FLOW's shaders

| Term | Source in the plugin |
|---|---|
| $\partial_t h = -\nabla\!\cdot\mathbf{q}$ | `Simulation_FluidTransport` — `Depth -= Σoutflow; += Σinflow` |
| $\partial_t \mathbf{q} = -\kappa\,\nabla H$ | `Simulation_FluidForces` — `outflow += (H − H_nbr)·PhysicsDamping`, scaled by `PhysicsSpeed` |
| $H = z_b + h$ | `Shared.cginc` — `total = GroundHeight + Depth` |
| $\lvert\mathbf{q}\rvert \le h$ | `LimitOutflow(outflow, Depth)` |

> **Caveat for the talk.** $\kappa$ is lumped, not a calibrated gravity/roughness. FLOW is a real-time
> *approximate* solver — sound for *relative* hydraulic plausibility (which is what a duel asks for), not for
> quantitative discharge.

What the interior cannot supply on its own is what happens at the lake margin $\Gamma$ — the channel inlets
fed by Lake Condah. That missing equation is the boundary condition, and it is the only thing we are unsure of.

---

## 3. The boundary condition — three models

### (0) Inflow condition — *the wrong model*

**Neumann · prescribes a flux.**

$$
\mathbf{q}\cdot\mathbf{n}\,\big|_{\Gamma} = q_{\text{in}}(\theta),
\qquad \theta = q_{\text{in}}
$$

Prescribes the **rate** water crosses the boundary. But a reservoir does not meter a discharge — it presents
a **level**. Forcing a fixed $q_{\text{in}}$ keeps pushing water in regardless of how full the channels
already are, so the solver answers with unphysical velocities and splashing, and $q_{\text{in}}$ carries no
meaning a knowledge holder can judge.

### (1) Constant stage condition — *right physics, no time*

**Dirichlet · prescribes a level.**

$$
H\big|_{\Gamma} = z_{\text{sill}} + b,
\qquad \theta = b
$$

Now we set the boundary's **water-surface elevation**, not its flux — the reservoir condition. Discharge into
each channel becomes emergent, responding to the head difference against the interior. A channel $c$ only comes
alive once the lake clears its entrance sill,

$$
z_{\text{sill}} + b \;>\; z_{\text{sill}}^{(c)},
$$

the threshold structure that makes the engineering legible. The system settles to a single steady state.

### (2) Seasonal stage condition — *current model*

**Dirichlet · a level that moves in time.**

$$
H\big|_{\Gamma} = h_{\text{bc}}(t) = z_{\text{sill}} + b + a\,S\!\big(\varphi(t);\,r,d\big),
\qquad
\varphi(t) = \left(\frac{t}{T} - \psi\right)\bmod 1
$$

The prescribed level is now a **hydrograph**, and the shape $S:[0,1]\to[0,1]$ is a smoothstep
**rise → held peak → recession** pulse with two parameters of its own — the rise fraction $r$ and the plateau
width (peak duration) $d$. With $\mathrm{s}(x)=x^2(3-2x)$ the smoothstep, rise span $r(1-d)$ and fall span
$(1-r)(1-d)$:

$$
S(\varphi;r,d) =
\begin{cases}
\mathrm{s}\!\left(\dfrac{\varphi}{r(1-d)}\right), & 0 \le \varphi < r(1-d)\ \text{ (rise)}\\[8pt]
1, & r(1-d) \le \varphi < r(1-d)+d\ \text{ (held peak)}\\[8pt]
1-\mathrm{s}\!\left(\dfrac{\varphi-r(1-d)-d}{(1-r)(1-d)}\right), & \text{otherwise (recession)}
\end{cases}
$$

Smoothstep rather than linear ramps because a corner in the boundary height sends an artificial surge into the
domain that looks like a real wave. The channel-activation thresholds from the constant model are now crossed
**dynamically** as the lake rises and falls, so wetting and drying cycle over a season — the behaviour
archaeologists and knowledge holders can actually assess. A warm-up ramp brings the level in smoothly before
$t=0$ so the boundary never shocks the solver.

This is the **five-parameter sweep**. The searched vector is

$$
\theta = \big(\,
\underset{\text{base stage}}{b},\;
\underset{\text{amplitude}}{a},\;
\underset{\text{peak phase}}{\psi},\;
\underset{\text{rise fraction}}{r},\;
\underset{\text{peak duration}}{d}
\,\big),
$$

with only the datum $z_{\text{sill}}$ and the period $T$ held fixed.

---

## The same equation, gaining terms

The move from wrong to current is not three unrelated models. Once the boundary is a *level* (Dirichlet, not
Neumann), each step simply adds a term to $h_{\text{bc}}$:

$$
\begin{aligned}
h_{\text{bc}} &= z_{\text{sill}} \\[2pt]
h_{\text{bc}} &= z_{\text{sill}} + b \\[2pt]
h_{\text{bc}}(t) &= z_{\text{sill}} + b + a\,S(\varphi(t))
\end{aligned}
$$

| Line | Adds | Meaning |
|---|---|---|
| $z_{\text{sill}}$ | datum | the controlling crest, from the terrain — fixed |
| $+\,b$ | constant stage | the dry-season floor — **searched** |
| $+\,a\,S(\varphi;r,d)$ | seasonal swing | flood amplitude *and* the timing/shape of the pulse — **all searched** |

The seasonal term carries **five** searched axes in total: the two level terms $b, a$, and the three that
shape the pulse $S$ — peak phase $\psi$, rise fraction $r$, and peak duration $d$. Only the datum
$z_{\text{sill}}$ and the period $T$ are held fixed.

| Searched axis | Symbol | Role in the BC |
|---|---|---|
| Base stage    | $b$    | dry-season floor (m vs sill); the level at the trough. Negative sits below the sill and flow stops |
| Amplitude     | $a$    | floor→peak range; peak stage $= z_{\text{sill}} + b + a$ |
| Peak phase    | $\psi$ | where the rise *begins*, as a fraction of the period — slides the pulse through the year |
| Rise fraction | $r$    | share of the non-plateau cycle spent rising; $r<0.5$ = fast rise, slow recession (flood pulse) |
| Peak duration | $d$    | fraction of the cycle the peak is held flat before receding |

> In a **two-still** duel only $b$ and $a$ are legible from a pair of images; the timing axes $\psi, r, d$ are
> expressible only once the duel plays the checkpoint sequence back over time.

---

## 4. Closing the loop — preferential Bayesian optimization

The forward model maps a parameter point to the space–time field a person sees. Over the parameter space we
place a Gaussian-process prior on a latent **plausibility** function $f$, and each duel is a noisy comparison
of two points under it.

$$
f \sim \mathcal{GP}\big(0,\; k(\theta, \theta')\big)
$$

$$
P\big(\theta_A \succ \theta_B\big) = \Phi\!\left(\frac{f(\theta_A) - f(\theta_B)}{\sqrt{2}\,\sigma}\right)
$$

Each recorded preference updates the posterior over $f$; an acquisition rule then picks the next pair to show.
The most plausible regime is

$$
\theta^{\star} = \arg\max_{\theta}\, f(\theta).
$$

Because $\theta = (b, a, \psi, r, d)$ lives **entirely in the boundary condition**, what we are inferring *is
the hydrology* — with the terrain held fixed by the DEM.

---

## Model fidelity — how FLOW compares to HEC-RAS

FLOW is a real-time solver, so it is *not* simply "more simplified than HEC-RAS." It is **differently**
simplified: it keeps a term HEC-RAS's default drops (local inertia), and drops things both HEC-RAS modes keep
(physical friction, calibrated wave speed). It is not a strict subset of either.

```
Diffusive Wave  ────────  Local-Inertial  ────────  Full Shallow Water
(HEC-RAS default)         (e.g. LISFLOOD-FP)         (HEC-RAS "SWE" option)
                                 ▲
                          FLOW sits near here
                          — but with uncalibrated friction and celerity
```

- **HEC-RAS Diffusion Wave** (its default) drops *all* acceleration: water-surface slope is balanced against
  Manning friction, giving a nonlinear diffusion equation for depth.
- **HEC-RAS Full SWE** (optional) keeps local + advective acceleration, pressure gradient, Manning friction,
  eddy viscosity, and Coriolis.
- **FLOW** keeps *local* acceleration (the flux $\mathbf{q}$ has memory) and the pressure gradient, but drops
  advection and replaces physical friction and celerity with lumped tuning constants.

### Term by term

| Momentum term | HEC-RAS Full SWE | HEC-RAS Diffusive *(default)* | FLOW |
|---|:--:|:--:|:--:|
| Mass conservation | ✓ | ✓ | ✓ exact |
| Pressure gradient $g\nabla H$ | ✓ | ✓ | ✓ as $\kappa\nabla H$ |
| **Local acceleration** $\partial_t\mathbf{q}$ | ✓ | ✗ | **✓** flux accumulates |
| **Advective acceleration** $(u\!\cdot\!\nabla)u$ | ✓ | ✗ | ✗ |
| Bed friction | Manning $n$ (quadratic, depth-scaled) | Manning $n$ | linear lumped drag — no $n$ |
| Eddy viscosity / turbulence | ✓ | ✗ | lumped "viscosity", non-physical |
| Coriolis | ✓ (optional) | ✗ | ✗ |
| Subgrid bathymetry | ✓ | ✓ | ✗ — one bed sample per cell |
| Gravity-scaled celerity $\sqrt{gh}$ | ✓ | ✓ | ✗ — $\kappa$ has no $g$ |
| Numerics | implicit finite-volume | implicit FV | explicit + clamp limiter |

### Side by side with the diffusion wave equation

HEC-RAS's default writes the whole model as one nonlinear diffusion of the water-surface elevation $z_s$
($z_s = z_b + h$); FLOW keeps the flux $\mathbf{q}$ as a state and evolves it. Same continuity, different
closure:

| | HEC-RAS 2D — Diffusion Wave | FLOW — local-inertial pipe |
|---|---|---|
| Continuity | $\partial_t h = \nabla\!\cdot(\beta\,\nabla z_s) + q$ | $\partial_t h = -\nabla\!\cdot\mathbf{q}$ |
| Closure | $\beta = \dfrac{R^{2/3}h}{n\,\lvert\nabla z_s\rvert^{1/2}}$ | $\partial_t\mathbf{q} = -\kappa\,\nabla z_s$ |
| Character | zero-inertia; Manning friction | local inertia; lumped drag, $\lvert\mathbf{q}\rvert\le h$ |
| Equation type | single parabolic (nonlinear diffusion) | two-field damped wave |
| Flux ↔ slope | algebraic, instantaneous | differential (flux accelerates; has memory) |
| Friction | Manning $n$ (calibrated) | lumped linear drag (uncalibrated) |
| Flux law | $h\mathbf{V}\propto h^{5/3}\lvert\nabla z_s\rvert^{1/2}$ | $\mathbf{q}\propto \nabla z_s$ (depth-blind driving) |
| Diffusivity | $\beta$ state-dependent | $\approx \kappa/c$ (constant, lumped) |
| Near flat water | $\beta\to\infty$ (stiff) | finite (stable) |

The sharpest line is the diffusivity. Take FLOW's quasi-steady limit ($\partial_t\mathbf{q}\approx 0$, drag $c$
balancing the driving): $\mathbf{q}\approx -(\kappa/c)\nabla z_s$, so
$\partial_t h \approx \nabla\!\cdot\big((\kappa/c)\nabla z_s\big)$ — a **linear** diffusion with a **constant**
coefficient, where HEC-RAS's $\beta$ depends on depth, hydraulic radius, Manning's $n$, and the slope itself.
Even where the two look most alike, FLOW's conveyance is constant and theirs is state-dependent. And the
$\beta\to\infty$ stiffness at flat water is exactly the failure the local-inertial form (LISFLOOD-FP, Bates et
al. 2010) was built to avoid — FLOW makes the same trade: give up the calibrated Manning diffusivity for the
robustness of the inertial formulation.

<details>
<summary>LaTeX for this comparison (slide-ready, renders to a cropped image)</summary>

```latex
\documentclass[border=8pt]{standalone}
\usepackage{amsmath, booktabs, array}
\begin{document}
\begin{tabular}{c}

\begin{tabular}{@{}p{5.9cm}@{\hspace{1.2em}}p{6.0cm}@{}}
\textbf{HEC-RAS 2D --- Diffusion Wave} & \textbf{FLOW --- Local-Inertial Pipe} \\
\midrule
$\dfrac{\partial h}{\partial t} = \nabla\!\cdot(\beta\,\nabla z_s) + q$
  & $\dfrac{\partial h}{\partial t} = -\nabla\!\cdot\mathbf{q}$ \\[12pt]
$\beta = \dfrac{R^{2/3}\,h}{n\,|\nabla z_s|^{1/2}}$
  & $\dfrac{\partial \mathbf{q}}{\partial t} = -\kappa\,\nabla z_s$ \\[12pt]
\footnotesize zero-inertia; Manning friction
  & \footnotesize local inertia; lumped drag, $|\mathbf{q}|\le h$ \\
\end{tabular} \\[16pt]

\begin{tabular}{@{}lll@{}}
\toprule
Aspect & HEC-RAS Diffusion Wave & FLOW \\
\midrule
Equation type        & single parabolic (nonlinear diffusion) & two-field damped wave (local-inertial) \\
Flux--slope relation & algebraic, instantaneous               & differential (flux accelerates; has memory) \\
Local inertia $\partial_t\mathbf{q}$ & none (zero-inertia)     & yes \\
Advection            & none                                   & none \\
Friction             & Manning $n$ (calibrated)               & lumped linear drag (uncalibrated) \\
Flux law             & $h\mathbf{V}\propto h^{5/3}\,|\nabla z_s|^{1/2}$ & $\mathbf{q}\propto \nabla z_s$ (depth-blind driving) \\
Diffusivity          & $\beta=\dfrac{R^{2/3}h}{n\,|\nabla z_s|^{1/2}}$ (state-dep.) & $\approx \kappa/c$ (constant, lumped) \\
Near flat water      & $\beta\!\to\!\infty$ (stiff)            & finite (stable) \\
\bottomrule
\end{tabular} \\[10pt]

\begin{tabular}{@{}p{12.4cm}@{}}
\footnotesize $z_s = z_b + h$.\quad HEC-RAS: zero-inertia, Manning-calibrated \emph{nonlinear} diffusion.
FLOW: local-inertial, lumped-drag, \emph{$\sim$linear} pipe --- keeps the inertia the diffusion wave
drops, drops the friction and $h^{5/3}|\nabla z_s|^{1/2}$ conveyance law it keeps.
\end{tabular}

\end{tabular}
\end{document}
```
</details>

### The four simplifications that matter most

1. **No advective acceleration.** The flux is driven purely by surface slope; momentum is not transported by
   the flow. Fine for slow spreading flow, wrong for fast channelised flow with recirculation.
2. **No Manning's $n$.** Both HEC-RAS modes use a calibrated, depth-scaled, quadratic friction law. FLOW has a
   linear lumped drag with no roughness coefficient — there is nothing to fit against field data.
3. **Celerity is not gravity-scaled.** Real gravity waves travel at $u \pm \sqrt{gh}$; FLOW's propagation
   speed is the tuning knob `PhysicsSpeed`, so **flood-wave arrival timing is not trustworthy**.
4. **No subgrid terrain.** HEC-RAS represents within-cell bathymetry via face profiles; FLOW takes one bed
   height per column, so a channel narrower than a few cells is under-resolved.

### What the framework can and cannot claim

| FLOW represents faithfully | FLOW does **not** represent |
|---|---|
| Which channels wet and dry as the lake level changes | Absolute velocities (m/s) |
| Spatial extent of inundation for a given stage | Peak discharge |
| *Relative* comparison of two regimes over the same terrain | Flood-wave timing |
| Mass balance | Sensitivity to roughness |

The left column is continuity- and geometry-dominated — what FLOW gets right. The right column is friction-
and inertia-dominated — what the simplifications corrupt. The modelling choices were made to stay in the left
column:

- **Stage** (a water *level*, geometry-driven) is the search parameter — not **discharge** or **roughness**,
  the quantities the simplifications most corrupt.
- A duel elicits a **relative** preference between two regimes, not an absolute measurement.

So the honest framing for a reviewer who knows HEC-RAS: *this is not hydraulic prediction; it is elicitation
of relative plausibility over a parameter FLOW resolves well, with the terrain fixed by LiDAR.*

---

## Symbols

| Symbol | Meaning |
|---|---|
| $h$ | water depth |
| $\mathbf{q}$ | inter-column flux (has memory) |
| $H = z_b + h$ | water-surface elevation (stage) |
| $z_b$ | bed elevation — the DEM |
| $\kappa$ | lumped conveyance (`PhysicsDamping × PhysicsSpeed`) |
| $\Omega,\ \Gamma$ | domain interior, and its lake-margin boundary |
| $z_{\text{sill}}$ | reference crest elevation (datum) — fixed |
| $b,\ a,\ \psi,\ r,\ d$ | the five searched axes: base stage, amplitude, peak phase, rise fraction, peak duration — the vector $\theta$ |
| $S(\varphi;r,d)$ | seasonal rise→held-peak→recession shape, $[0,1]\to[0,1]$ |
| $\varphi,\ T$ | cycle phase $\varphi(t)=(t/T-\psi)\bmod 1$; period $T$ — fixed |
| $f$ | latent plausibility over parameter space |
| $\Phi$ | standard-normal CDF (probit link) |
| $\theta_A \succ \theta_B$ | "$A$ preferred to $B$" in a duel |

---

**In one line:** fixed two-field shallow water on fixed terrain,
$\partial_t h = -\nabla\!\cdot\mathbf{q},\ \partial_t\mathbf{q} = -\kappa\nabla H$;
the unknown is the boundary level $h_{\text{bc}} = z_{\text{sill}} + b + a\,S(\varphi(t);r,d)$;
and preferential Bayesian optimization infers the plausible $(b, a, \psi, r, d)$ from expert duels.
