extends CharacterBody2D
class_name Player

@export var speed = 200
var hp: int = 3

func _ready() -> void:
    _spawn()

func _spawn() -> void:
    position = Vector2(0, 0)

func take_damage(d: int) -> void:
    hp = hp - d
    if hp <= 0:
        _die()

func _die() -> void:
    queue_free()