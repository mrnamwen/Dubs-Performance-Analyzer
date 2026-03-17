# Dub's Performance Analyzer - Claude Code Integration

## Overview

This fork of Dub's Performance Analyzer (DPA) includes an embedded HTTP server that exposes
live RimWorld profiling data as JSON. It is designed for consumption by Claude Code or other
local tools to analyze tick performance and identify mods causing TPS loss.

## Quick Start

1. Launch RimWorld with DPA enabled
2. The HTTP server starts automatically on `http://localhost:9823/`
3. Open the DPA window in-game (click the Analyzer icon)
4. Select a profiling category (Tick is most useful for TPS analysis)
5. Select an entry to begin profiling (e.g., "Tick List" under the Tick tab)
6. Poll the API endpoints below from Claude Code

## API Endpoints

### `GET /api/status`
Returns server status and whether profiling is active.

```json
{
  "server": "Dubs Performance Analyzer",
  "version": "1.6.0.1",
  "timestamp": "2026-03-17T10:30:00.000Z",
  "isProfiling": true,
  "isPaused": false,
  "category": "Tick",
  "logCount": 500,
  "profilerCount": 42,
  "updateAverageMs": 16.5000
}
```

**Check this first.** If `isProfiling` is `false`, no data will be available. The user needs
to open the DPA window and select a profiling category.

### `GET /api/summary`
Returns all current profile logs with mod attribution, sorted by CPU impact.
This is the primary endpoint for identifying performance bottlenecks.

Each profile entry includes:
- `key` / `label` - Method identifier
- `mod` - Which mod owns this method
- `averageMs` - Average milliseconds per tick/update cycle
- `maxMs` - Peak milliseconds observed
- `totalMs` - Total milliseconds in the measurement window
- `calls` - Total call count
- `percent` - Fraction of frame time consumed (1.0 = 100%)

Also includes `modSummary` which aggregates all method times per mod, sorted by total time descending.

### `GET /api/snapshot`
Returns the full snapshot including raw ring-buffer time-series data for every active profiler.
This is a large response. Use it when you need to analyze timing patterns over time.

Each profiler in `timeSeries` contains:
- `times[]` - Ring buffer of 2000 elapsed-ms measurements
- `hits[]` - Ring buffer of 2000 call-count measurements
- `currentIndex` - Current write position in the ring buffer

To read the ring buffer in chronological order, start from `(currentIndex + 1) % 2000`
and wrap around.

### `GET /api/profiler/{key}`
Returns detailed time-series data for a single profiler by its key.
URL-encode the key if it contains special characters.

### `GET /api/export`
Exports a full snapshot to a JSON file on disk and returns the file path.

```json
{
  "status": "exported",
  "path": "/path/to/RimWorld/SaveData/Analyzer/Exports/snapshot_2026-03-17_10-30-00.json"
}
```

### `GET /api/profiles`
Alias for `/api/summary`.

## Analysis Workflow for Claude Code

### Step 1: Check if profiling is active
```
curl http://localhost:9823/api/status
```
If `isProfiling` is false, instruct the user to open the DPA window in RimWorld and
select a Tick category entry.

### Step 2: Get the mod summary
```
curl http://localhost:9823/api/summary
```
Look at the `modSummary` array. Mods are sorted by `totalMs` descending.
The top entries are the biggest contributors to tick time.

### Step 3: Identify specific slow methods
From the `profiles` array in the summary, look for entries with high `averageMs`,
high `percent`, or high `maxMs`. The `mod` field tells you which mod owns each method.

### Step 4: Deep-dive with time-series data (optional)
```
curl http://localhost:9823/api/profiler/{key}
```
Use this to see if a method has consistent overhead or intermittent spikes.

### Step 5: Export for offline analysis
```
curl http://localhost:9823/api/export
```
This saves a full snapshot to disk that can be read later.

## Understanding the Data

### Tick vs Update vs GUI
- **Tick** - Game simulation logic. Multiple ticks per frame. This is what affects TPS.
- **Update** - Per-frame logic (rendering, UI updates). Affects FPS.
- **GUI** - Drawing/rendering. Affects FPS.

For TPS analysis, focus on the **Tick** category.

### Key Metrics
- **averageMs** - The average time this method takes per tick cycle. Higher = slower ticks.
- **percent** - What fraction of the total tick/update time this method consumes.
  Values above 0.1 (10%) are significant.
- **maxMs** - The worst-case time. Spiky methods can cause periodic lag.
- **calls** - How many times this method was called. High call counts with even
  small per-call times can add up.

### Common Performance Culprits
- **Pathfinding** (FindPath) - Often the #1 tick consumer in large colonies
- **WorkGivers / JobGivers** - How pawns decide what to do
- **ThinkNodes** - Pawn AI decision trees
- **MapComponent ticks** - Per-map logic from mods
- **WorldComponent ticks** - World-level mod logic
- **Stat calculations** - Cached stat lookups that mods may invalidate

### Mod Attribution
The `mod` field maps each profiled method to its owning mod via assembly metadata.
- `"RimWorld Core"` - Base game code
- `"Unity Engine"` - Unity internals
- `"System"` - .NET framework
- Any other string - A mod name (e.g., "Vanilla Expanded Framework")

## Configuration

The HTTP server port and auto-start can be configured:
- In-game: DPA Settings tab > HTTP Server section
- Default port: `9823`
- Auto-start: enabled by default

## File Export

Exported JSON files are saved to:
```
{RimWorld SaveData}/Analyzer/Exports/snapshot_{timestamp}.json
```

The export contains the same data as `/api/snapshot`, suitable for offline analysis.
