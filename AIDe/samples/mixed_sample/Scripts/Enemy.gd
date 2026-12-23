extends Node2D

signal died

func hit(d: int) -> void:
    emit_signal("died")
    queue_free()