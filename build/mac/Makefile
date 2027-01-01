VERSION ?= 1.0.0
ARCH ?= arm64

# The oldest macOS the native libraries we compile run on. Without it clang targets the macOS
# version it builds on, so 7z.so would stop loading on older macOS whenever the runner is
# upgraded. 12.0 matches the minimum of the stalker-gamma executable .NET builds.
export MACOSX_DEPLOYMENT_TARGET = 12.0

CUR_DIR = $(realpath .)
ROOT = $(realpath ../../)

BUILD_DIR = $(CUR_DIR)/build

CURL_IMPERSONATE_VERSION = v2.5.0
ifeq ($(ARCH),x64)
    CURL_ARCH := x86_64
else ifeq ($(ARCH),arm64)
    CURL_ARCH := arm64
else
    CURL_ARCH := unknown
endif
CURL_BUILD_DIR = $(BUILD_DIR)/curl-impersonate
CURL_IMPERSONATE_ARCHIVE = $(CURL_BUILD_DIR)/libcurl-impersonate-$(CURL_IMPERSONATE_VERSION).$(CURL_ARCH)-macos.tar.gz
CURL_IMPERSONATE_DL_URL = https://github.com/lexiforest/curl-impersonate/releases/download/$(CURL_IMPERSONATE_VERSION)/libcurl-impersonate-$(CURL_IMPERSONATE_VERSION).$(CURL_ARCH)-macos.tar.gz

# 7-Zip only publishes the 7zz executable for macOS, so build the 7z.so library
# (all formats) from source. cmpl_mac_{arm64,x64}.mak writes to b/m_{arm64,x64}.
7Z_VERSION = 26.06
7Z_SRC_NAME = 7z$(subst .,,$(7Z_VERSION))-src.tar.xz
7Z_BUILD_DIR = $(BUILD_DIR)/7zip
7Z_ARCHIVE = $(7Z_BUILD_DIR)/$(7Z_SRC_NAME)
7Z_DL_URL = https://github.com/ip7z/7zip/releases/download/$(7Z_VERSION)/$(7Z_SRC_NAME)
7Z_FORMAT_DIR = $(7Z_BUILD_DIR)/CPP/7zip/Bundles/Format7zF
7Z_LIB = $(7Z_FORMAT_DIR)/b/m_$(ARCH)/7z.so

STALKER_GAMMA_BUILD_DIR = $(BUILD_DIR)/stalker-gamma-cli
STALKER_RESOURCES_DIR = $(STALKER_GAMMA_BUILD_DIR)/resources
STALKER_GAMMA_CLI_PROJECT = $(ROOT)/stalker-gamma-cli/stalker-gamma-cli.csproj

STALKER_GAMMA_SERVER_BUILD_DIR = $(BUILD_DIR)/stalker-gamma-server
STALKER_GAMMA_SERVER_PROJECT = $(ROOT)/stalker-gamma-cli-server/stalker-gamma-cli-server.csproj
STALKER_GAMMA_SERVER_RID = osx-$(ARCH)

build:
	mkdir $(BUILD_DIR)

	# curl-impersonate
	mkdir $(CURL_BUILD_DIR)
	curl -Lo $(CURL_IMPERSONATE_ARCHIVE) $(CURL_IMPERSONATE_DL_URL)
	tar -xvzf $(CURL_IMPERSONATE_ARCHIVE) -C $(CURL_BUILD_DIR)

	# 7zip
	mkdir $(7Z_BUILD_DIR)
	curl -Lo $(7Z_ARCHIVE) $(7Z_DL_URL)
	tar -xf $(7Z_ARCHIVE) -C $(7Z_BUILD_DIR)
	# one job per core: an unlimited -j starts all ~290 compiles at once, which can stall a
	# small CI runner until the job is cancelled
	# MY_ARCH replaces the makefile's own, which targets an older macOS than MACOSX_DEPLOYMENT_TARGET
	$(MAKE) -j$(shell sysctl -n hw.ncpu) -C $(7Z_FORMAT_DIR) -f ../../cmpl_mac_$(ARCH).mak \
		MY_ARCH="-arch $(CURL_ARCH) -mmacosx-version-min=$(MACOSX_DEPLOYMENT_TARGET)"
	vtool -show-build $(7Z_LIB) | grep -q "minos $(MACOSX_DEPLOYMENT_TARGET)$$" \
		|| (echo "7z.so doesn't target macOS $(MACOSX_DEPLOYMENT_TARGET)"; vtool -show-build $(7Z_LIB); exit 1)

	# build stalker-gamma-cli
	mkdir $(STALKER_GAMMA_BUILD_DIR)
	dotnet publish -c Release $(STALKER_GAMMA_CLI_PROJECT) -o $(STALKER_GAMMA_BUILD_DIR) -p:Version=$(VERSION)

	# cleanup stalker-gamma-cli debug files
	rm $(STALKER_GAMMA_BUILD_DIR)/*.pdb
	rm -rf $(STALKER_GAMMA_BUILD_DIR)/*.dSYM

	# copy dependency artifacts to stalker-gamma-cli
	mkdir $(STALKER_RESOURCES_DIR)
	curl -Lo $(STALKER_GAMMA_BUILD_DIR)/cacert.pem "https://curl.se/ca/cacert.pem"
	cp $(CURL_BUILD_DIR)/libcurl-impersonate.4.8.0.dylib $(STALKER_GAMMA_BUILD_DIR)/libcurl-impersonate.dylib
	cp $(7Z_LIB) $(STALKER_RESOURCES_DIR)/7z.so
	cp $(CUR_DIR)/README.md $(STALKER_GAMMA_BUILD_DIR)/

	# build stalker-gamma-server
	mkdir $(STALKER_GAMMA_SERVER_BUILD_DIR)
	dotnet publish -c Release $(STALKER_GAMMA_SERVER_PROJECT) -r $(STALKER_GAMMA_SERVER_RID) -o $(STALKER_GAMMA_SERVER_BUILD_DIR) -p:Version=$(VERSION)
	rm -f $(STALKER_GAMMA_SERVER_BUILD_DIR)/*.pdb

archive:
	tar -czvf stalker-gamma+mac.$(ARCH).tar.gz --directory=$(STALKER_GAMMA_BUILD_DIR) .
	tar -czvf stalker-gamma-server+mac.$(ARCH).tar.gz --directory=$(STALKER_GAMMA_SERVER_BUILD_DIR) .

clean:
	rm -rf $(BUILD_DIR)
