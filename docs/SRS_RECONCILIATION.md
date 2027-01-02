# SRS v3 Reconciliation Guide (`ForgeGuard_SRS_v3_with_front_matter_3.docx`)

This guide lists the exact text updates recommended for `ForgeGuard_SRS_v3_with_front_matter_3.docx` so the document matches the implemented codebase 1:1. *(The `.docx` file itself was left untouched.)*

---

## 1. Project Naming Consistency (Title Page vs. Declaration)
- **Where:** Declaration (p. 2) and Section 1.1 / Headers.
- **Current:** Cover page says *"ForgeGuard Industrial Anomaly Detection and Prediction system."*, while Declaration says *"Real-time Industrial IoT Sensor Monitor"*.
- **Recommended Edit:** Standardize on **"ForgeGuard: Real-Time Industrial IoT Sensor Monitor"** across the cover page, declaration, and running headers.

## 2. Read-Only 3D Digital Twin Visualization (`M1`–`M6`)
- **Where:** Section 1.3 (Scope), Section 1.5 (Goals & Objectives), Section 3.3.8 (`FR-08` Live Dashboard), Section 3.5.5 (React), Chapter 4 Architecture (`Figure 4.1`, `Figure 4.12`).
- **Recommended Edit:** Add a concise paragraph stating that the React presentation layer includes a **read-only 3D Digital Twin** (Three.js / React Three Fiber loading `pumps.glb` for `pump1`–`pump3`) with status color-coding (`Normal` = green, `Warning` = amber, `Critical` = red, `SensorOffline` = grey), click-to-inspect Segment Tree statistics, vibration-scaled impeller/chassis animation, and an automatic **2D card fallback** when WebGL or model loading is unavailable. Explicitly state that the 3D view **never generates telemetry and never issues machine-control commands**.

## 3. Data Sources & Synthetic Fault Injection (`I1b`)
- **Where:** Section 1.3 (Out of scope), Section 2.2.5 (CIRA Dataset), Section 3.5.6–3.5.7.
- **Recommended Edit:** Clarify that CIRA centrifugal pump recordings contain **normal operation only** (no failure labels). To evaluate point, contextual, collective, and multivariate anomalies (`I7`) and live fault drills (`X1`), `simulator/simulator.py` (`I1b`) injects controlled synthetic faults calibrated to CIRA running levels (`A_ACR_Pmp.SV` ≈ 34.5 m/s², `A_Temp.PV` ≈ 39 °C).

## 4. Actual MQTT Topic & Last Will Contract (`FR-02`, `FR-07`)
- **Where:** Section 2.2.2, Section 3.3.2 (`FR-02`), Section 3.3.7 (`FR-07`), Section 4.3.
- **Current:** Example topic reads `factory/line1/motor3/vibration`.
- **Recommended Edit:** Update topic examples to match the implemented contract (`docs/contracts.md`):
  - Telemetry topic: `factory/line1/{device_id}/telemetry` (`device_id` ∈ `{pump1, pump2, pump3}`, JSON `{device_id, time, vibration, temp}`, QoS 1).
  - Last Will & online status topic: `factory/line1/{device_id}/status` (`will_set` payload `{device_id, status: "offline", source: "lwt", timestamp}`, QoS 1, retained).

## 5. `NFR 3.4.6` Security & Local TLS Note
- **Where:** Section 3.4.6 (Security and Authentication).
- **Recommended Edit:** Note that local/viva demonstrations run Eclipse Mosquitto with `allow_anonymous false` and username/password authentication (`forgeguard_pub` / `forgeguard_sub`) over `127.0.0.1:1883`, while **TLS encryption on port 8883** is recommended for production factory deployments.

## 6. Optional Enrichment Modules (`N5`, `D5`, `D6`, `D8`)
- **Where:** Section 1.3 or Appendix / Chapter 4.
- **Recommended Edit:** Optionally add a brief note referencing the supporting academic modules implemented alongside the core pipeline: custom reliable TCP framing (`N5`), five sorting algorithms from scratch (`D5`), late-reading reorder & window statistics (`D6`), and empirical DSA benchmark charts (`D8`).

## 7. Course / Supervisor Attribution
- **Where:** Cover Page & Acknowledgement.
- **Recommended Edit:** Confirm consistent attribution for project supervisor **Ms. Hijab Zaidi** (and course instructors where applicable, e.g., **Mr. Muhammad Nazir**).
