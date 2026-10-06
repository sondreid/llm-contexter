OUT ?= publish
BIN ?= $(HOME)/.local/bin

.PHONY: build install

build:
	dotnet publish src/LlmContexter -c Release -o $(OUT)

install: build
	mkdir -p $(BIN)
	cd $(OUT) && find . -type f -exec rm -f "$(BIN)/{}" \;
	cp -R $(OUT)/. $(BIN)/
	$(BIN)/llm-contexter --help > /dev/null && echo "installed $(BIN)/llm-contexter"
