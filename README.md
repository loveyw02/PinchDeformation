# Pinch Deformation Detecting (PDD)

Unity XR research prototype for detecting pinch deformation from right-hand XR joint poses and using the measured deformation to control interaction gain in 1D and 2D tasks.

The project is built on Unity's XR Interaction Toolkit sample assets, but the project-specific implementation is centered on the `Assets/Scripts` PDD components and the custom scenes in `Assets/Scenes`.

## Project Goals

- Estimate pinch state and post-pinch deformation from hand-tracking joints.
- Map calibrated pinch deformation (`PinchD`) to control-display gain (`CD gain`).
- Support a 1D slider matching task and a 2D path tracing task.
- Record reproducible 2D tracing trial samples for later analysis.
- Keep generated Unity cache files out of version control.

## Environment

- Unity Editor: `6000.3.9f1`
- Render pipeline: Universal Render Pipeline `17.3.0`
- XR packages:
  - Meta XR SDK All `201.0.0`
  - XR Interaction Toolkit `3.4.0`
  - XR Management `4.5.4`
  - OpenXR `1.16.1`
  - Input System `1.18.0`

The package versions are pinned in `Packages/manifest.json` and `Packages/packages-lock.json`.

## Repository Layout

```text
Assets/
  Scenes/
    ForcePinch.unity
    PinchInteraction.unity
    SampleScene.unity
  Scripts/
    PinchDeformationForceData.cs
    PinchDeformationPinchDistanceInput.cs
    PinchDeformationCdGainSliderDriver.cs
    PinchDeformationCdGainTransformDriver.cs
    PinchDeformationSliderHandleGrabInput.cs
    Task1DSliderValueController.cs
    Task2DCdGainCursorDriver.cs
    Task2DShapePath.cs
    Task2DTrialLogger.cs
    TaskSelection.cs
  XRI_Examples/
    Unity XR Interaction Toolkit example assets retained as dependencies/reference material.
Packages/
ProjectSettings/
```

Generated Unity folders such as `Library/`, `Temp/`, `Logs/`, `UserSettings/`, and IDE-generated project files are intentionally ignored by Git.

## Main Scenes

- `Assets/Scenes/ForcePinch.unity`: primary PDD experiment scene with calibration UI, 1D task, 2D task, pinch deformation input, CD gain drivers, and trial logging.
- `Assets/Scenes/PinchInteraction.unity`: related pinch-interaction scene with the same core PDD components.
- `Assets/XRI_Examples/Scenes/XRI_Examples_Main.unity`: original XR Interaction Toolkit sample scene, currently still listed in Unity build settings as sample/reference content.

For experiments, open `Assets/Scenes/ForcePinch.unity` unless you intentionally need the XRI sample scene.

## Core Implementation

### Pinch Sensing

`PinchDeformationPinchDistanceInput` reads right-hand poses through `XRHandSubsystem`. It uses the thumb tip and index tip distance to detect pinch state, then computes post-pinch deformation from distances between:

- index distal and thumb distal
- index intermediate and thumb distal
- index proximal and thumb proximal

After the configured pinch hold duration, the component exposes:

- current pinch distance in meters
- normalized pinch amount
- initial deformation baseline
- current `PinchD`
- pinch and pinch-deformation activity flags
- joint-resolution diagnostics

### Force and CD Gain Mapping

`PinchDeformationForceData` provides the central signal pipeline. It supports three input modes:

- `PinchDistance`: uses `PinchDeformationPinchDistanceInput`
- `Esp32Udp`: listens for UDP samples, default port `4210`
- `Manual`: inspector-controlled fallback value

The current implementation calibrates three `PinchD` anchors:

- minimal deformation
- moderate deformation
- maximal deformation

Those anchors are mapped to configurable CD gain values:

- minimal `PinchD` -> high gain, default `4.0`
- moderate `PinchD` -> baseline gain, default `1.0`
- maximal `PinchD` -> low gain, default `0.25`

Calibration uses per-level hold windows and k-means-style anchor estimation. Invalid samples and calibration failures are reported through Unity logs rather than silently ignored.

### Interaction Drivers

- `PinchDeformationCdGainSliderDriver`: applies CD gain to a UI `Slider`.
- `PinchDeformationCdGainTransformDriver`: applies CD gain to transform movement.
- `Task2DCdGainCursorDriver`: applies CD gain to a 2D tracing cursor.
- `PinchDeformationSliderHandleGrabInput`: tracks slider handle grab state through XR interactable events.

The drivers can require an active pinch and include release rollback stabilization to reduce discontinuities after releasing interaction.

### Tasks

`TaskSelection` controls whether the 1D or 2D task root is active and can gate task start behind calibration.

`Task1DSliderValueController` manages the 1D target/user slider display. Target generation can use a deterministic seed, currently defaulting to `20260515`.

`Task2DShapePath` generates target paths for 2D tracing:

- circle
- square
- triangle
- spiral
- star

It also provides coordinate conversion between canvas-local units and meters, plus nearest-path error computation.

`Task2DTrialLogger` records 2D tracing samples at a configurable frequency, default `100 Hz`.

## 2D Trial Logs

2D logs are written as CSV files under:

```text
Application.persistentDataPath/Task2DTracingLogs/
```

File names include participant id, condition id, trial id, shape, and timestamp.

Each CSV contains:

- sample index
- Unity time in seconds
- participant, condition, and trial IDs
- path shape
- pinch state
- pinch deformation active state
- cursor position in meters
- hand position in meters
- `PinchD`
- raw `pd_value`
- current CD gain
- nearest-path error in meters

## Getting Started

1. Clone the repository.
2. Open the project root in Unity Hub using Unity `6000.3.9f1`.
3. Let Unity restore packages from `Packages/manifest.json`.
4. Open `Assets/Scenes/ForcePinch.unity`.
5. Confirm XR hand tracking is enabled for the target runtime/device.
6. Enter Play Mode.
7. Run calibration through the scene UI, then start the selected task.

## Reproducibility Notes

- Unity package versions are locked in `Packages/packages-lock.json`.
- The 1D target generator supports deterministic target randomization.
- 2D task logs include trial metadata and timestamped sample rows.
- Runtime logs report missing hand tracking, invalid pinch distances, UDP parsing failures, and calibration failures.
- Unity-generated cache folders are excluded from Git and should be regenerated locally by Unity.

## Known Limitations

- The active PDD workflow depends on right-hand XR hand tracking through `XRHandSubsystem`.
- Build settings still include the original XRI example scene; use `ForcePinch.unity` for PDD experiments unless build settings are intentionally changed.
- Calibration values are runtime state and are not currently persisted across sessions.
- No automated Unity test suite is currently included for the PDD scripts.

## License and Third-Party Content

This repository includes Unity XR Interaction Toolkit sample content and Meta XR dependencies. Review `LICENSE.md`, package licenses, and Unity/Meta asset terms before redistribution or publication.
