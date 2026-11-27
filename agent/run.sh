#!/usr/bin/env bash
# Shorthand for: python run.py [backend].
cd "$(dirname "$0")" && exec "$(command -v python3 || command -v python)" run.py "$@"
