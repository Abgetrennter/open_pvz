# SPDX-License-Identifier: GPL-3.0-or-later
extends Node
## Thin simulation-clock bridge for Godot presentation nodes (including legacy-path ReanimPlayer).
## Logic lives exclusively in pure C# OpenPvz.Core.World; this node mirrors World.SimTime read-only.

var current_time: float = 0.0


func set_sim_time(sim_time: float) -> void:
	current_time = sim_time


func reset() -> void:
	current_time = 0.0
