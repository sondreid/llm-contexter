OUT ?= publish
BIN ?= $(HOME)/.local/bin

.PHONY: build install

build:
	dotnet publish src/LlmContexter -c Release -o $(OUT)

install: build
	mkdir -p $(BIN)
	cp -R $(OUT)/. $(BIN)/
