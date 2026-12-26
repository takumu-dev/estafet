#!/bin/bash
# Gives the program the settings of ROS, which has Gazebo, and the Python libraries of Gazebo.
set -e
# shellcheck disable=SC1091 # The file is only in the image.
source /opt/ros/lyrical/setup.bash
vendor=/opt/ros/lyrical/opt
# Only these two, so that the program does not get other Python packages of ROS.
export PYTHONPATH="$vendor/gz_msgs_vendor/lib/python:$vendor/gz_transport_vendor/lib/python"
exec /opt/estafet/bin/python -m estafet_world "$@"
