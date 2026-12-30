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
      WORLD, "arm-grpc", "arm-ros2", "arm-text", "cnc-opcua", "fleet", "inspection", "launcher",
      "scheduler", "storage-soap", "vehicle", "vehicle-broker", "wash-modbus",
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
