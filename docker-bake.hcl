# Builds the images of the programs together. scripts/build-images.sh uses this file.

variable "TAG" {
  default = "local"
}

# The world with 3D is large, so a fast run uses "world-fast" in its place.
variable "WORLD" {
  default = "world"
}

target "programs" {
  matrix = {
    program = [
      WORLD, "brontavel-b6", "frasmark-m5", "grumholt-300", "launcher", "okulavo-s2", "ostrimek-t6",
      "scheduler", "spulvana-w2", "stavrack-h20", "trolvanti-fleet", "trolvanti-v1", "vehicle-broker",
      "web-proxy",
    ]
  }
  name   = program
  target = program
  tags   = ["estafet-${program}:${TAG}"]
}

# Only the edit mode of the start command uses it.
target "factory-editor" {
  target = "factory-editor"
  tags   = ["estafet-factory-editor:${TAG}"]
}
