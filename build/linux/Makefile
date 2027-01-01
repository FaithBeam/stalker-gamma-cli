VERSION ?= 1.0.0
ARCH ?= x64

CUR_DIR = $(realpath .)
ROOT = $(realpath ../../)

BUILD_DIR = $(CUR_DIR)/build

CURL_IMPERSONATE_VERSION = v2.5.0
ifeq ($(ARCH),x64)
    CURL_ARCH := x86_64
else ifeq ($(ARCH),arm64)
    CURL_ARCH := aarch64
else
    CURL_ARCH := unknown
endif
CURL_BUILD_DIR = $(BUILD_DIR)/curl-impersonate
CURL_IMPERSONATE_ARCHIVE = $(CURL_BUILD_DIR)/libcurl-impersonate-$(CURL_IMPERSONATE_VERSION).$(CURL_ARCH)-linux-gnu.tar.gz
CURL_IMPERSONATE_DL_URL = https://github.com/lexiforest/curl-impersonate/releases/download/$(CURL_IMPERSONATE_VERSION)/libcurl-impersonate-$(CURL_IMPERSONATE_VERSION).$(CURL_ARCH)-linux-gnu.tar.gz

# 7-Zip only publishes the 7zz executable for Linux, so build the 7z.so library
# (all formats) from source with gcc/g++.
# x64 uses the plain C/C++ build: the assembler-optimized one needs asmc or uasm.
# arm64 uses the GNU assembler that comes with gcc.
7Z_VERSION = 26.06
7Z_SRC_NAME = 7z$(subst .,,$(7Z_VERSION))-src.tar.xz
ifeq ($(ARCH),x64)
    7Z_MAK := cmpl_gcc.mak
    7Z_OUT := b/g
else ifeq ($(ARCH),arm64)
    7Z_MAK := cmpl_gcc_arm64.mak
    7Z_OUT := b/g_arm64
else
    7Z_MAK := unknown
    7Z_OUT := unknown
endif
7Z_BUILD_DIR = $(BUILD_DIR)/7zip
7Z_ARCHIVE = $(7Z_BUILD_DIR)/$(7Z_SRC_NAME)
7Z_DL_URL = https://github.com/ip7z/7zip/releases/download/$(7Z_VERSION)/$(7Z_SRC_NAME)
7Z_FORMAT_DIR = $(7Z_BUILD_DIR)/CPP/7zip/Bundles/Format7zF
7Z_LIB = $(7Z_FORMAT_DIR)/$(7Z_OUT)/7z.so

# The libgit2 that comes with LibGit2Sharp can't use OpenSSL 4, the only one that e.g. Ubuntu 26.10
# and Fedora 45 install, so build the same commit with a patch and replace it.
LIBGIT2_BUILD_DIR = $(BUILD_DIR)/libgit2
LIBGIT2_ARCHIVE = $(LIBGIT2_BUILD_DIR)/libgit2.tar.gz
LIBGIT2_PATCH = $(CUR_DIR)/libgit2-openssl-4.patch
# the project that references LibGit2Sharp, whose package has the commit in an MSBuild property
LIBGIT2_PROJECT = $(ROOT)/Stalker.Gamma/Stalker.Gamma.csproj

STALKER_GAMMA_BUILD_DIR = $(BUILD_DIR)/stalker-gamma-cli
STALKER_RESOURCES_DIR = $(STALKER_GAMMA_BUILD_DIR)/resources
STALKER_GAMMA_CLI_PROJECT = $(ROOT)/stalker-gamma-cli/stalker-gamma-cli.csproj

STALKER_GAMMA_SERVER_BUILD_DIR = $(BUILD_DIR)/stalker-gamma-server
STALKER_GAMMA_SERVER_PROJECT = $(ROOT)/stalker-gamma-cli-server/stalker-gamma-cli-server.csproj
STALKER_GAMMA_SERVER_RID = linux-$(ARCH)

ifeq ($(ARCH),x64)
    APPIMAGETOOL_ARCH := x86_64
else ifeq ($(ARCH),arm64)
    APPIMAGETOOL_ARCH := aarch64
else
    APPIMAGETOOL_ARCH := unknown
endif
APPIMAGETOOL = $(BUILD_DIR)/appimagetool.AppImage
APPIMAGETOOL_DL_URL = https://github.com/AppImage/appimagetool/releases/download/continuous/appimagetool-$(APPIMAGETOOL_ARCH).AppImage
APPDIR = $(CUR_DIR)/stalker-gamma.AppDir
APPIMAGE = $(CUR_DIR)/stalker-gamma+linux.$(ARCH).AppImage
SERVER_APPDIR = $(CUR_DIR)/stalker-gamma-server.AppDir
SERVER_APPIMAGE = $(CUR_DIR)/stalker-gamma-server+linux.$(ARCH).AppImage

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
	# drop -Werror: newer gcc (16+) emits false-positive -Warray-bounds warnings in 7-Zip sources
	# one job per core: an unlimited -j starts all ~290 compiles at once, which can stall a
	# small CI runner until the job is cancelled
	$(MAKE) -j$(shell nproc) -C $(7Z_FORMAT_DIR) -f ../../$(7Z_MAK) CFLAGS_WARN_WALL="-Wall -Wextra"

	# build stalker-gamma-cli
	mkdir $(STALKER_GAMMA_BUILD_DIR)
	dotnet publish -c Release $(STALKER_GAMMA_CLI_PROJECT) -o $(STALKER_GAMMA_BUILD_DIR) -p:Version=$(VERSION)

	# cleanup stalker-gamma-cli debug files
	rm $(STALKER_GAMMA_BUILD_DIR)/*.pdb
	rm $(STALKER_GAMMA_BUILD_DIR)/*.dbg

	# libgit2, with the options LibGit2Sharp.NativeBinaries builds it with. Its file name has the
	# commit, so the published one not being there means it isn't the one LibGit2Sharp loads
	# REGEX_BACKEND and USE_HTTP_PARSER keep it from using this computer's libraries, which the
	# user's may not have
	mkdir $(LIBGIT2_BUILD_DIR)
	set -e; \
	commit=$$(dotnet msbuild $(LIBGIT2_PROJECT) -getProperty:libgit2_hash); \
	name=git2-$$(echo "$$commit" | cut -c1-7); \
	test -f "$(STALKER_GAMMA_BUILD_DIR)/lib$$name.so" \
		|| { echo "LibGit2Sharp's lib$$name.so wasn't published"; exit 1; }; \
	curl -fLo $(LIBGIT2_ARCHIVE) "https://github.com/libgit2/libgit2/archive/$$commit.tar.gz"; \
	tar -xzf $(LIBGIT2_ARCHIVE) -C $(LIBGIT2_BUILD_DIR) --strip-components=1; \
	patch -d $(LIBGIT2_BUILD_DIR) -p1 < $(LIBGIT2_PATCH); \
	cmake -S $(LIBGIT2_BUILD_DIR) -B $(LIBGIT2_BUILD_DIR)/build -DCMAKE_BUILD_TYPE=Release \
		-DBUILD_TESTS=OFF -DBUILD_CLI=OFF -DUSE_SSH=exec -DUSE_HTTPS=OpenSSL-Dynamic \
		-DUSE_BUNDLED_ZLIB=ON -DREGEX_BACKEND=builtin -DUSE_HTTP_PARSER=builtin \
		-DLIBGIT2_FILENAME="$$name"; \
	cmake --build $(LIBGIT2_BUILD_DIR)/build -j$(shell nproc); \
	cp -L "$(LIBGIT2_BUILD_DIR)/build/lib$$name.so" "$(STALKER_GAMMA_BUILD_DIR)/lib$$name.so"

	# copy dependency artifacts to stalker-gamma-cli
	mkdir $(STALKER_RESOURCES_DIR)
	curl -Lo $(STALKER_GAMMA_BUILD_DIR)/cacert.pem "https://curl.se/ca/cacert.pem"
	cp $(CURL_BUILD_DIR)/libcurl-impersonate.so.4.8.0 $(STALKER_GAMMA_BUILD_DIR)/libcurl-impersonate.so
	cp $(7Z_LIB) $(STALKER_RESOURCES_DIR)/7z.so
	cp $(CUR_DIR)/README.md $(STALKER_GAMMA_BUILD_DIR)/

	# build stalker-gamma-server
	mkdir $(STALKER_GAMMA_SERVER_BUILD_DIR)
	dotnet publish -c Release $(STALKER_GAMMA_SERVER_PROJECT) -r $(STALKER_GAMMA_SERVER_RID) -o $(STALKER_GAMMA_SERVER_BUILD_DIR) -p:Version=$(VERSION)
	rm -f $(STALKER_GAMMA_SERVER_BUILD_DIR)/*.pdb

$(APPIMAGETOOL):
	curl -Lo $(APPIMAGETOOL) $(APPIMAGETOOL_DL_URL)
	chmod +x $(APPIMAGETOOL)

appimage: $(APPIMAGETOOL)
	mkdir -p $(APPDIR)/usr/bin/
	cp -r $(STALKER_GAMMA_BUILD_DIR)/. $(APPDIR)/usr/bin/
	chmod -R a+rX $(APPDIR)
	$(APPIMAGETOOL) $(APPDIR) $(APPIMAGE)
	chmod +x $(APPIMAGE)
	mkdir -p $(SERVER_APPDIR)/usr/bin/
	cp -r $(STALKER_GAMMA_SERVER_BUILD_DIR)/. $(SERVER_APPDIR)/usr/bin/
	chmod -R a+rX $(SERVER_APPDIR)
	$(APPIMAGETOOL) $(SERVER_APPDIR) $(SERVER_APPIMAGE)
	chmod +x $(SERVER_APPIMAGE)

archive:
	tar -cvJf stalker-gamma-cli.tar.xz --directory=$(STALKER_GAMMA_BUILD_DIR) .

clean:
	rm -rf $(BUILD_DIR)
