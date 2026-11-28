@echo off
rem RL training CLI - see Training\README.md.   Examples:
rem   Training\train.cmd train --hours 2
rem   Training\train.cmd status
rem   Training\train.cmd stop
rem Uses the training venv (Python 3.10.12 + mlagents 1.2.0.dev0). Override with RL_PYTHON.
setlocal
if "%RL_PYTHON%"=="" set "RL_PYTHON=python"
set "PYTHONPATH=%~dp0"
set "PYTHONUTF8=1"
"%RL_PYTHON%" -m rl %*
